using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A controller is made as its page has it from the first create.
    /// The engine reads the type, the preset and the settings of a slot from
    /// arrays that a UI pass fills, and it runs many passes between two of those.
    /// A new PlayStation controller was on, with its device, before its type was
    /// there. Windows and an open game got an Xbox controller first, for as long
    /// as a create takes.</summary>
    public partial class DeviceUnassignConfigLifecycleTests
    {
        /// <summary>Two Xbox controllers that are off, a device for a third one,
        /// and an engine without the driver: it notes what each create asks for
        /// and makes nothing. A slot asks again only for another type or preset,
        /// or once it was off. The slots are wired to the engine as the window
        /// does it.</summary>
        private sealed class StartingSlots : IDisposable
        {
            public static readonly Guid Source = new("55555555-5555-5555-5555-555555555555");
            private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;
            private static readonly FieldInfo EngineField = typeof(InputService).GetField("_inputManager", Inside);

            private readonly List<int> _nintendoOrder = SettingsManager.NintendoSlotOrder;
            private readonly List<int> _vrOrder = SettingsManager.VrSlotOrder;
            private readonly string[] _stamps = Enumerable.Range(0, InputManager.MaxPads).Select(SettingsManager.GetWireStamp).ToArray();

            public readonly MainViewModel Vm;
            public readonly InputService Input;
            public readonly DeviceService Devices;
            public readonly InputManager Engine = new();
            public readonly List<string> Asked = new();
            public int Buttons; // of the layout the last create found

            public StartingSlots()
            {
                SettingsManager.NintendoSlotOrder = new List<int>();
                SettingsManager.VrSlotOrder = new List<int>();
                (Vm, Input, _, Devices, _, _) = ArrangePendingTopologyEdit();
                AddDevice(Source, "Source C").InputState = new CustomInputState();
                Input.RefreshDeviceList();
                SettingsManager.SlotEnabled[0] = SettingsManager.SlotEnabled[1] = false;
                Engine.HMaestroCreateForTest = (type, preset) =>
                {
                    Asked.Add($"{type} {preset}");
                    Buttons = Engine.SlotCustomLayouts[2].Buttons;
                    return null;
                };
                EngineField.SetValue(Input, Engine);
                Devices.SlotStarting += Input.SyncSlotToEngine;
                UiPass();
            }

            public void Dispose()
            {
                EngineField.SetValue(Input, null);
                SettingsManager.NintendoSlotOrder = _nintendoOrder;
                SettingsManager.VrSlotOrder = _vrOrder;
                for (int i = 0; i < _stamps.Length; i++) SettingsManager.StampNintendoWire(i, _stamps[i]);
            }

            /// <summary>The virtual controllers that run, by number.</summary>
            public IVirtualController[] Running
                => (IVirtualController[])typeof(InputManager).GetField("_virtualControllers", Inside).GetValue(Engine);

            /// <summary>One pass of the engine, and the create that it
            /// starts.</summary>
            public void Pass()
            {
                typeof(InputManager).GetMethod("UpdateVirtualDevices", Inside).Invoke(Engine, null);
                foreach (var create in (Task[])typeof(InputManager).GetField("_pendingConnectTask", Inside).GetValue(Engine))
                    create?.Wait(5000);
            }

            /// <summary>Has an engine pass follow each change that the pages see
            /// while a profile is applied.</summary>
            public void PassMeanwhile(Action before = null)
            {
                foreach (var pad in Vm.Pads)
                    pad.PropertyChanged += (_, _) =>
                    {
                        if (!InputService.VmMappingsStale) return;
                        before?.Invoke();
                        Pass();
                    };
            }

            /// <summary>What a UI pass gives the engine.</summary>
            public void UiPass() => typeof(InputService).GetMethod("SyncViewModelToPadSettings", Inside).Invoke(Input, null);
        }

        /// <summary>A virtual controller that runs, without the driver.</summary>
        private sealed class RunningController : IVirtualController
        {
            public bool Ended;
            public VirtualControllerType Type => VirtualControllerType.PlayStation;
            public bool IsConnected => !Ended;
            public int FeedbackPadIndex { get; set; }
            public void Connect() { }
            public void Disconnect() => Ended = true;
            public void Dispose() => Ended = true;
            public void SubmitGamepadState(Gamepad gp) { }
            public void RegisterFeedbackCallback(int padIndex, Vibration[] vibrationStates) { }
        }

        /// <summary>The type and the preset of a new controller reach the engine
        /// before the slot is on, and again before it gets a device. The first
        /// pass that finds both asks for that controller, and no pass asks for
        /// another one.</summary>
        [Theory]
        [InlineData(VirtualControllerType.PlayStation)]
        [InlineData(VirtualControllerType.Nintendo)]
        [InlineData(VirtualControllerType.Extended)]
        public void ANewController_IsMadeAsItsTypeAtOnce(VirtualControllerType type)
        {
            using var at = new StartingSlots();
            string wanted = $"{type} {InputManager.GetDefaultProfileId(type)}";
            var known = new List<string>();
            at.Devices.SlotStarting += slot => known.Add(
                $"{(SettingsManager.SlotCreated[slot] ? "on" : "off")}: {at.Engine.SlotControllerTypes[slot]} {at.Engine.SlotProfileIds[slot]}");

            Assert.Equal(2, at.Devices.CreateSlot(type));
            at.Pass();
            Assert.Empty(at.Asked);
            at.Devices.AssignDeviceToSlot(StartingSlots.Source, 2);
            at.Pass();
            at.UiPass();
            at.Pass();

            Assert.Equal(new[] { wanted }, at.Asked);
            Assert.Equal(new[] { "off: " + wanted, "on: " + wanted }, known);
        }

        /// <summary>A script can pick the preset of a controller without a device
        /// and give it one, or the type of a controller that is off and turn it
        /// on, all before the next UI pass. The first create has the
        /// pick.</summary>
        [Fact]
        public void WhatIsPickedRightBeforeAControllerStarts_IsInItsFirstCreate()
        {
            using var at = new StartingSlots();
            Assert.Equal(2, at.Devices.CreateSlot(VirtualControllerType.PlayStation));
            at.UiPass();
            at.Vm.Pads[2].ProfileId = "dualshock-4-v2";
            at.Devices.AssignDeviceToSlot(StartingSlots.Source, 2);
            at.Pass();
            Assert.Equal(new[] { "PlayStation dualshock-4-v2" }, at.Asked);

            at.Devices.SetSlotEnabled(2, false);
            at.Pass();
            at.Vm.Pads[2].OutputType = VirtualControllerType.Nintendo;
            at.Devices.SetSlotEnabled(2, true);
            at.Pass();
            Assert.Equal(new[] { "PlayStation dualshock-4-v2", "Nintendo " + InputManager.DefaultNintendoProfileId }, at.Asked);
        }

        /// <summary>The engine's passes go on while a profile is applied. They
        /// find its new controller on, with the device, before its type and its
        /// settings are there, and make nothing. The first pass after it asks for
        /// the right controller. A profile gives a slot another type the same
        /// way, here one that waited for a device as an Xbox controller.</summary>
        [Theory]
        [InlineData(VirtualControllerType.PlayStation, false)]
        [InlineData(VirtualControllerType.PlayStation, true)]
        [InlineData(VirtualControllerType.Extended, false)]
        public void AProfile_MakesItsControllersAsTheirTypeAtOnce(VirtualControllerType type, bool wasThere)
        {
            using var at = new StartingSlots();
            Assert.Equal(2, at.Devices.CreateSlot(type));
            if (type == VirtualControllerType.Extended) at.Vm.Pads[2].ExtendedConfig.ButtonCount = 20;
            at.Devices.AssignDeviceToSlot(StartingSlots.Source, 2);
            var profile = at.Input.SnapshotCurrentProfile();
            var info = at.Devices.DeleteSlot(2);
            at.Input.OnSlotDeleted(2, info.Type, info.OldGroupPosition);
            if (wasThere) Assert.Equal(2, at.Devices.CreateSlot());
            at.UiPass();
            at.Pass();
            Assert.Empty(at.Asked);

            int ready = 0;
            at.PassMeanwhile(before: () =>
            {
                if (SettingsManager.SlotCreated[2] && SettingsManager.GetAssignedSlots(StartingSlots.Source).Contains(2)) ready++;
            });
            at.Input.ApplyProfile(profile);
            Assert.True(ready > 0);
            Assert.Empty(at.Asked);

            at.Pass();
            Assert.Equal(new[] { $"{type} {InputManager.GetDefaultProfileId(type)}" }, at.Asked);
            if (type == VirtualControllerType.Extended) Assert.Equal(20, at.Buttons);
        }

        /// <summary>A controller that runs and is in the next profile too is
        /// neither ended nor made again.</summary>
        [Fact]
        public void ARunningController_StaysThroughAProfileThatHasIt()
        {
            using var at = new StartingSlots();
            Assert.Equal(2, at.Devices.CreateSlot(VirtualControllerType.PlayStation));
            at.Devices.AssignDeviceToSlot(StartingSlots.Source, 2);
            at.UiPass();
            var running = new RunningController();
            at.Running[2] = running;

            at.PassMeanwhile();
            at.Input.ApplyProfile(at.Input.SnapshotCurrentProfile());
            at.UiPass();
            at.Pass();

            Assert.Same(running, at.Running[2]);
            Assert.False(running.Ended);
            Assert.Empty(at.Asked);
        }

        /// <summary>The window has the engine told of a slot that starts, and
        /// holds the creates while the settings file is read again.</summary>
        [Fact]
        public void TheWindowTellsTheEngineOfASlotThatStarts()
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "MainWindow.xaml.cs"));
            Assert.Contains("_deviceService.SlotStarting += _inputService.SyncSlotToEngine;", text);
            Assert.Contains("using (_inputService.HoldCreates()) _settingsService.Reload();", text);
        }
    }
}
