using System;
using System.Linq;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Touchpad;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The mapping grid's touchpad rows follow each pad's own settings
    /// (InputService's picker reads them per pad): a pad whose joystick output
    /// is on offers its stick, and a pad with no entry of its own offers none,
    /// whatever the other pad has.
    /// </summary>
    public class TouchpadPerPadChoiceTests
    {
        private const string G = "11111111-2222-3333-4444-555555555555";

        private static TouchpadSettingsEntry Entry(string guid, int idx, TouchpadGestureSettings s)
            => new TouchpadSettingsEntry { DeviceGuid = guid, TouchpadIndex = idx, Settings = s };

        /// <summary>The descriptors the grid offers a two-pad device with no
        /// live wrapper: numPads comes from the persisted
        /// CapTouchpadCount.</summary>
        private static string[] Descriptors(TouchpadSettingsEntry[] entries)
        {
            var ud = new UserDevice
            {
                InstanceGuid = Guid.Parse(G),
                ProductName = "Steam Controller",
                CapType = InputDeviceType.Gamepad,
                HasTouchpad = true,
                CapTouchpadCount = 2,
            };
            return (MappingDisplayResolver.BuildInputChoices(ud, pad => TouchpadGestureSettings.ResolveForPad(entries, G, pad), null)
                    ?? Array.Empty<InputChoice>())
                .Select(c => c.Descriptor).ToArray();
        }

        [Fact]
        public void EachPadOffersItsStick_ByItsOwnSettings()
        {
            var both = Descriptors(new[]
            {
                Entry(G, 0, new TouchpadGestureSettings { Enabled = true, EnableJoystickOutput = true }),
                Entry(G, 1, new TouchpadGestureSettings { Enabled = true, EnableJoystickOutput = true }),
            });
            Assert.Contains("Touchpad 0 StickX", both);
            Assert.Contains("Touchpad 1 StickX", both);

            // One pad set up: its stick alone. The other pad has no entry and
            // reads the defaults.
            var one = Descriptors(new[]
            {
                Entry(G, 0, new TouchpadGestureSettings { Enabled = true, EnableJoystickOutput = true }),
            });
            Assert.Contains("Touchpad 0 StickX", one);
            Assert.DoesNotContain("Touchpad 1 StickX", one);
        }
    }

    /// <summary>
    /// The Touchpad group writes and reads the settings of the pad its
    /// selector picks, and its live view draws that pad. Runs serialized
    /// because it swaps SettingsManager statics.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class TouchpadPerPadSyncTests : IDisposable
    {
        private static readonly Guid Dev = new("dddddddd-eeee-ffff-0000-111111111111");

        private readonly SettingsCollection _savedSettings;
        private readonly DeviceCollection _savedDevices;

        public TouchpadPerPadSyncTests()
        {
            _savedSettings = SettingsManager.UserSettings;
            _savedDevices = SettingsManager.UserDevices;
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _savedSettings;
            SettingsManager.UserDevices = _savedDevices;
        }

        private static PadSetting Arrange(TouchpadSettingsEntry[] legacy)
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();

            var ud = new UserDevice
            {
                InstanceGuid = Dev,
                ProductName = "Steam Controller",
                CapType = InputDeviceType.Gamepad,
                HasTouchpad = true,
                CapTouchpadCount = 2,
                IsOnline = true,
            };
            lock (SettingsManager.UserDevices.SyncRoot)
                SettingsManager.UserDevices.Items.Add(ud);

            var ps = new PadSetting { TouchpadSettings = legacy };
            var us = new UserSetting { InstanceGuid = Dev, MapTo = 0 };
            us.SetPadSetting(ps);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(us);
            return us.GetPadSetting();
        }

        /// <summary>The pad page reloads these settings on every peripheral
        /// status change, and every region change the reload raises marks the
        /// settings dirty. A reload that changes nothing therefore raises
        /// nothing, with or without an imported region on a mapping source,
        /// or PadForge.xml is rewritten on every reload (audit of
        /// 2026-10-27: every 30 s on a PC with a Logitech receiver).</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AReloadThatChangesNothing_RaisesNoRegionChange(bool imported)
        {
            var savedSets = SettingsManager.SlotMappingSets;
            var sets = new MappingSet[InputManager.MaxPads];
            if (imported)
            {
                sets[0] = new MappingSet();
                sets[0].Rows.Add(new MappingRow
                {
                    Target = "KbmMouseX",
                    Sources = { new MappingSource { Descriptor = "Touchpad 0 Pointer X", ParamPointerExtent = 1.2, ParamPointerCenter = 0.7 } },
                });
            }
            SettingsManager.SlotMappingSets = sets;
            try
            {
                Arrange(null);
                var vm = new PadViewModel(0);
                vm.LoadTouchpadGestureSettingsForActiveDevice();
                // The imported region shows on the card (positive control).
                Assert.Equal(imported ? 1.2 : 1.0, vm.TouchpadPointerRegionSizeX, 9);
                Assert.Equal(imported ? 0.7 : 0.5, vm.TouchpadPointerRegionCenterX, 9);

                var raised = new System.Collections.Generic.List<string>();
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != null && e.PropertyName.StartsWith("TouchpadPointerRegion", StringComparison.Ordinal))
                        raised.Add(e.PropertyName);
                };
                vm.LoadTouchpadGestureSettingsForActiveDevice();
                Assert.Empty(raised);
                Assert.Equal(imported ? 1.2 : 1.0, vm.TouchpadPointerRegionSizeX, 9);
            }
            finally { SettingsManager.SlotMappingSets = savedSets; }
        }

        [Fact]
        public void Push_StampsRegionSchema_SoADeliberateFullScreenResetSurvives()
        {
            // The load-bearing half of moving the authored-but-default repair
            // into the resolver. Anything the push writes is current user
            // intent, so it must be stamped post-repair. Without the stamp a
            // freshly authored entry carries schema 0, the resolver repairs
            // it, and a deliberate reset to full screen (authored true at the
            // identity region) is cleared, which is the precise bug
            // PointerRegionAuthored exists to prevent.
            var ps = Arrange(null);
            var vm = new PadViewModel(0);
            vm.LoadTouchpadGestureSettingsForActiveDevice();

            // Drag the region away and back, which is how a user
            // deliberately lands on full screen. Assigning 1.0 straight
            // onto the 1.0 default is a no-op: SetProperty returns false,
            // nothing pushes, and the test would prove nothing.
            vm.TouchpadPointerRegionSizeX = 0.6;
            vm.TouchpadPointerRegionSizeX = 1.0;

            Assert.NotNull(ps.TouchpadSettings);   // the push actually ran

            var entry = ps.TouchpadSettings.Single(e => e.TouchpadIndex == 0);
            Assert.True(entry.Settings.PointerRegionAuthored);
            Assert.Equal(1, entry.Settings.RegionSchema);

            // And it must survive the resolver, which is where the repair runs.
            var resolved = TouchpadGestureSettings.ResolveEntryForPad(
                ps.TouchpadSettings, Dev.ToString(), 0);
            Assert.True(resolved.Settings.PointerRegionAuthored);
        }

        private static int _dragSlot = 1900;

        /// <summary>What the pointer gets from a finger that goes this part of
        /// the pad in one report of 4 ms.</summary>
        private static float Drag(TouchpadGestureSettings pad, float way)
        {
            SourceCoercion.TouchpadMouseSettingsProvider = (_, __, ___) => pad;
            try
            {
                int slot = ++_dragSlot;   // the finger's state is kept per slot
                float x = 0f;
                foreach (var (at, ticks) in new[] { (0.5f, 0L), (0.5f + way, 40_000L) })
                {
                    var state = new CustomInputState
                    {
                        Touchpads = new[]
                        {
                            new TouchpadInputState
                            {
                                MaxFingers = 2, FingerX = new[] { at, 0f }, FingerY = new[] { 0.5f, 0f },
                                FingerPressure = new[] { 1f, 0f }, FingerDown = new[] { true, false },
                            },
                        },
                    };
                    SourceCoercion.BeginPollFrame();
                    x = SourceCoercion.ReadTouchpadMouseCounts(state, new MappingSource { Descriptor = "Touchpad 0 Finger 0 X" },
                        slot, deviceGuid: "", dtSeconds: 0.001f, forX: true, nowTicks: ticks, ticksPerSecond: 10_000_000).X;
                }
                return x;
            }
            finally { SourceCoercion.TouchpadMouseSettingsProvider = null; }
        }

        /// <summary>The card's Acceleration counts on the scale of the gyro's,
        /// as its design says: at 1 a quick flick goes twice as far, and a
        /// slow drag next to no further. It counted 128 times less, so even 5
        /// did almost nothing. A value that was saved then goes on moving the
        /// pointer as it did until the value itself is changed.</summary>
        [Fact]
        public void AnAccelerationSetOnTheCard_SpeedsAFlickUp_AndASavedOneStaysAsItWas()
        {
            var ps = Arrange(new[]
            {
                new TouchpadSettingsEntry { DeviceGuid = Dev.ToString(), TouchpadIndex = 0,
                    Settings = new TouchpadGestureSettings { MouseAcceleration = 5f } },
            });
            TouchpadGestureSettings Pad() => ps.TouchpadSettings.Single(e => e.TouchpadIndex == 0).Settings;
            const float flick = 0.1f, slow = 0.002f;   // 25 and 0.5 pad widths a second
            float flat = Drag(new TouchpadGestureSettings(), flick);
            float saved = Drag(Pad(), flick);
            Assert.Equal(1.125f, saved / flat, 3);

            var vm = new PadViewModel(0);
            vm.LoadTouchpadGestureSettingsForActiveDevice();
            vm.TouchpadMomentumFlingGain = 2;
            Assert.Equal(2f, Pad().MouseMomentumFlingGain);
            Assert.Equal(saved, Drag(Pad(), flick), 4);

            vm.TouchpadMouseAcceleration = 1;
            Assert.Equal(2f, Drag(Pad(), flick) / flat, 3);
            Assert.Equal(1.064f, Drag(Pad(), slow) / Drag(new TouchpadGestureSettings(), slow), 3);
        }

        /// <summary>The scale goes where the value goes: into a copy, and into
        /// the checksum the profiles tell two pads apart by. A setup saved
        /// before it keeps its checksum.</summary>
        [Fact]
        public void TheAccelerationsScale_IsCopiedAndCounted()
        {
            static PadSetting With(int schema) => new()
            {
                TouchpadSettings = new[]
                {
                    new TouchpadSettingsEntry { DeviceGuid = "dev", TouchpadIndex = 0,
                        Settings = new TouchpadGestureSettings { MouseAcceleration = 2f, AccelerationSchema = schema } },
                },
            };
            Assert.Equal(1, With(1).TouchpadSettings[0].Settings.Clone().AccelerationSchema);
            Assert.NotEqual(With(0).ComputeChecksum(), With(1).ComputeChecksum());
            Assert.Equal(With(0).ComputeChecksum(), With(0).ComputeChecksum());
        }

        [Fact]
        public void Sync_WritesOneEntryPerPad_AndTheSelectorPivotsTheWholeTab()
        {
            // CONTRACT CHANGE. Settings used to collapse to one entry per
            // device, with the pad selector driving only the recorder and
            // preview. They are now per (device, pad): a controller's left and
            // right pads are different hardware in different places under
            // different thumbs, and the owner asked for the whole tab to
            // follow the selector rather than the screen region alone.
            string g = Dev.ToString();
            var ps = Arrange(new[]
            {
                new TouchpadSettingsEntry { DeviceGuid = g, TouchpadIndex = 1,
                    Settings = new TouchpadGestureSettings { Enabled = true } },
                new TouchpadSettingsEntry { DeviceGuid = g, TouchpadIndex = 0,
                    Settings = TouchpadGestureSettings.Default() },
            });

            var vm = new PadViewModel(0);
            vm.LoadTouchpadGestureSettingsForActiveDevice();

            // Pad 0's own entry, not the "configured winner" across the device.
            Assert.False(vm.TouchpadGesturesEnabled);
            vm.TouchpadEnableJoystickOutput = true;

            var pad0 = ps.TouchpadSettings.Single(e => e.TouchpadIndex == 0);
            var pad1 = ps.TouchpadSettings.Single(e => e.TouchpadIndex == 1);
            Assert.True(pad0.Settings.EnableJoystickOutput);
            // Pad 1 is untouched: the edit belonged to pad 0 alone.
            Assert.False(pad1.Settings.EnableJoystickOutput);
            Assert.True(pad1.Settings.Enabled);

            // Switching pads pulls that pad's whole bundle in.
            vm.SelectedTouchpadIndex = 1;
            Assert.True(vm.TouchpadGesturesEnabled);          // pad 1 had Enabled
            Assert.False(vm.TouchpadEnableJoystickOutput);    // pad 0's edit did not leak

            vm.TouchpadEnableTaps = true;
            Assert.True(ps.TouchpadSettings.Single(e => e.TouchpadIndex == 1).Settings.EnableTaps);
            Assert.False(ps.TouchpadSettings.Single(e => e.TouchpadIndex == 0).Settings.EnableTaps);
        }

        /// <summary>The reported case (2026-12-01): a Steam Controller 2026
        /// assigned fresh, Click Haptics and Swipe Haptics turned on for the
        /// pad the selector picks. They stay on that pad. The other pad shows
        /// them off and plays none, since the engine reads each pad the same
        /// way.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void HapticsTurnedOnForOnePad_StayOnThatPad(int picked)
        {
            var ps = Arrange(null);
            var vm = new PadViewModel(0);
            vm.LoadTouchpadGestureSettingsForActiveDevice();
            vm.SelectedTouchpadIndex = picked;
            vm.TouchpadClickHapticsEnabled = true;
            vm.TouchpadSwipeHapticsEnabled = true;

            string g = Dev.ToString();
            int other = 1 - picked;
            Assert.True(TouchpadGestureSettings.ResolveForPad(ps.TouchpadSettings, g, picked).EnableClickHaptics);
            Assert.True(TouchpadGestureSettings.ResolveForPad(ps.TouchpadSettings, g, picked).EnableSwipeHaptics);
            Assert.False(TouchpadGestureSettings.ResolveForPad(ps.TouchpadSettings, g, other).EnableClickHaptics);
            Assert.False(TouchpadGestureSettings.ResolveForPad(ps.TouchpadSettings, g, other).EnableSwipeHaptics);

            vm.SelectedTouchpadIndex = other;
            Assert.False(vm.TouchpadClickHapticsEnabled);
            Assert.False(vm.TouchpadSwipeHapticsEnabled);
            vm.SelectedTouchpadIndex = picked;
            Assert.True(vm.TouchpadClickHapticsEnabled);
            Assert.True(vm.TouchpadSwipeHapticsEnabled);
        }
        [Fact]
        public void PositiveControl_BothPadEntriesSurviveAPush()
        {
            // Without this the test above could pass on a push that deleted
            // the sibling instead of leaving it alone.
            string g = Dev.ToString();
            var ps = Arrange(new[]
            {
                new TouchpadSettingsEntry { DeviceGuid = g, TouchpadIndex = 0,
                    Settings = TouchpadGestureSettings.Default() },
                new TouchpadSettingsEntry { DeviceGuid = g, TouchpadIndex = 1,
                    Settings = TouchpadGestureSettings.Default() },
            });
            var vm = new PadViewModel(0);
            vm.LoadTouchpadGestureSettingsForActiveDevice();
            vm.TouchpadEnableTaps = true;
            Assert.Equal(2, ps.TouchpadSettings.Count(e => e.TouchpadIndex is 0 or 1));
        }

        private static TouchpadInputState LivePad() => new TouchpadInputState(2);

        /// <summary>The Touchpad card's live view draws the pad its Touchpad
        /// Number picks (discussion #596: on a Steam Controller, Touchpad
        /// Number 2 kept drawing the first pad). A finger on the second pad
        /// shows under 2 and not under 1, and going back to 1 clears the
        /// second pad's last position, which the view keeps while a finger is
        /// up so a landing is drawn where it landed.</summary>
        [Fact]
        public void TheCardsLiveView_DrawsThePadItsTouchpadNumberPicks()
        {
            Arrange(Array.Empty<TouchpadSettingsEntry>());
            var vm = new PadViewModel(0);
            var pads = new[] { LivePad(), LivePad() };
            pads[1].FingerDown[0] = true;
            pads[1].FingerX[0] = 0.25f;
            pads[1].FingerY[0] = 0.75f;

            vm.ShowDeviceTouchpad(Dev, pads, false);
            Assert.False(vm.DeviceTouchDown0);

            vm.SelectedTouchpadIndex = 1;
            vm.ShowDeviceTouchpad(Dev, pads, false);
            Assert.True(vm.DeviceTouchDown0);
            Assert.Equal((0.25f, 0.75f), (vm.DeviceTouchX0, vm.DeviceTouchY0));

            pads[1].FingerDown[0] = false;
            vm.ShowDeviceTouchpad(Dev, pads, false);
            Assert.False(vm.DeviceTouchDown0);
            Assert.Equal((0.25f, 0.75f), (vm.DeviceTouchX0, vm.DeviceTouchY0));

            vm.SelectedTouchpadIndex = 0;
            vm.ShowDeviceTouchpad(Dev, pads, false);
            Assert.False(vm.DeviceTouchDown0);
            Assert.Equal((0f, 0f), (vm.DeviceTouchX0, vm.DeviceTouchY0));

            pads[0].FingerDown[1] = true;
            pads[0].FingerX[1] = 0.5f;
            pads[0].FingerY[1] = 0.4f;
            vm.ShowDeviceTouchpad(Dev, pads, false);
            Assert.True(vm.DeviceTouchDown1);
            Assert.Equal((0.5f, 0.4f), (vm.DeviceTouchX1, vm.DeviceTouchY1));
        }

        /// <summary>A change of the device picked under Driven by clears the
        /// last device's position, a pick past the pads the device reads now
        /// draws no finger, and no device draws no finger and no PlayStation
        /// outline.</summary>
        [Fact]
        public void TheCardsLiveView_ClearsAnotherDevicesPosition_AndDrawsNoPadPastTheDevicesOwn()
        {
            Arrange(Array.Empty<TouchpadSettingsEntry>());
            var vm = new PadViewModel(0);
            var first = new[] { LivePad() };
            first[0].FingerDown[0] = true;
            first[0].FingerX[0] = 0.9f;
            first[0].FingerY[0] = 0.1f;
            vm.ShowDeviceTouchpad(Dev, first, false);
            Assert.Equal((0.9f, 0.1f), (vm.DeviceTouchX0, vm.DeviceTouchY0));

            var other = new Guid("12345678-0000-0000-0000-00000000abcd");
            var second = new[] { LivePad() };
            vm.ShowDeviceTouchpad(other, second, true);
            Assert.False(vm.DeviceTouchDown0);
            Assert.Equal((0f, 0f), (vm.DeviceTouchX0, vm.DeviceTouchY0));
            Assert.True(vm.DeviceTouchTapered);

            vm.SelectedTouchpadIndex = 1;
            second[0].FingerDown[0] = true;
            vm.ShowDeviceTouchpad(other, second, true);
            Assert.False(vm.DeviceTouchDown0);

            vm.ShowDeviceTouchpad(Guid.Empty, null, false);
            Assert.False(vm.DeviceTouchDown0);
            Assert.False(vm.DeviceTouchDown1);
            Assert.False(vm.DeviceTouchTapered);
        }
    }
}
