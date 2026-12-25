using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.Steering;
using Xunit;

namespace PadForge.Tests
{
    [Collection("AudioProfileLifecycle")]
    public sealed class PeerWheelFrameTests
    {
        /// <summary>The poll ships a peer's wheel frame on every pass, and a
        /// frame the same as the last one sent goes no further than the
        /// compare. Making that compare built a list and an array on every
        /// pass, on the poll thread, and Vehicle mode's centering tail moves
        /// on most passes.</summary>
        [Fact]
        public void AnUnchangedPeerWheelFrameAllocatesNothing()
        {
            string path = "peer://wheel-frame/" + Guid.NewGuid().ToString("N");
            var sender = RemoteLinkOutputRouter.SendOutput;
            int sent = 0;
            var tail = OutputEffectCodec.CenteringTail.From(new CenteringFrame
            {
                Level = 3000, SpringCoefficient = 5000, SpringSaturation = 2000,
                DamperCoefficient = 4000, DamperSaturation = 6000, FrictionSaturation = 1000,
            });
            bool Ship() => RemoteLinkOutputRouter.ShipWheel(path, false, true, 1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100,
                900, 0, false, centering: tail);
            try
            {
                RemoteLinkOutputRouter.Register(path, "wheel-frame", 0);
                RemoteLinkOutputRouter.SendOutput = (_, _, _) => sent++;
                Assert.True(Ship());
                Assert.Equal(1, sent);
                Assert.All(AllocationWindow.Clean(() => Ship(), 100), bytes => Assert.Equal(0, bytes));
                Assert.Equal(1, sent);
                // A changed frame still goes out, and decodes as it was written.
                Assert.True(RemoteLinkOutputRouter.ShipWheel(path, false, true, 1200, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100,
                    900, 0, false, centering: tail));
                Assert.Equal(2, sent);
            }
            finally
            {
                RemoteLinkOutputRouter.Unregister(path);
                RemoteLinkOutputRouter.SendOutput = sender;
            }
        }

        /// <summary>A Thrustmaster runs a waveform itself, so the PC it is on
        /// hears of the wave when the game starts it or changes it, and of
        /// nothing while it goes on. Every step of the wave's level was a
        /// frame, and a report to the wheel.</summary>
        [Fact]
        public void AWaveGoesToTheWheelsPcOnce()
        {
            const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
            string path = "peer://wheel-wave/" + Guid.NewGuid().ToString("N");
            var (sender, settings, devices, created, enabled) = (RemoteLinkOutputRouter.SendOutput, SettingsManager.UserSettings,
                SettingsManager.UserDevices, SettingsManager.SlotCreated, SettingsManager.SlotEnabled);
            var manager = new InputManager();
            var frames = new List<OutputEffectCodec.WheelFrame>();
            try
            {
                RemoteLinkOutputRouter.Register(path, "wheel-wave", 0);
                RemoteLinkOutputRouter.SendOutput = (_, _, bytes) =>
                {
                    if (OutputEffectCodec.TryDecode(bytes, out var effect) && effect.Wheel.Period != 0) frames.Add(effect.Wheel);
                };
                var wheel = new UserDevice
                {
                    InstanceGuid = Guid.NewGuid(), DevicePath = path, IsOnline = true, VendorId = 0x044F, ProdId = 0xB66E,
                    ForceFeedbackState = new ForceFeedbackState(), InputState = new CustomInputState(),
                };
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserDevices.Items.Add(wheel);
                var setting = new UserSetting { InstanceGuid = wheel.InstanceGuid, MapTo = 0 };
                setting.SetPadSetting(new PadSetting { RotationRange = "540", AutoCenterStrength = "0", WheelRpmLeds = "0" });
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserSettings.Items.Add(setting);
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
                SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
                typeof(InputManager).GetField("_running", Private)!.SetValue(manager, true);
                manager.SlotControllerTypes[0] = VirtualControllerType.Extended;
                manager.VibrationStates[0] = new Vibration();

                var game = new FfbGame();
                void PlayOn()
                {
                    for (long end = Environment.TickCount64 + 60; Environment.TickCount64 < end; Thread.Sleep(5))
                    {
                        game.Play(manager.VibrationStates[0]);
                        typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!.Invoke(manager, new object[] { wheel });
                    }
                }
                game.Sine(5000);
                PlayOn();
                var wave = Assert.Single(frames);
                Assert.Equal((FfbEffectTypes.Sine, (short)16383, 100), (wave.Effect, wave.Peak, wave.Period));

                game.Sine(2500);
                PlayOn();
                Assert.Equal(2, frames.Count);
                Assert.Equal(8191, frames[1].Peak);
            }
            finally
            {
                typeof(InputManager).GetField("_running", Private)!.SetValue(manager, false);
                RemoteLinkOutputRouter.Unregister(path);
                (RemoteLinkOutputRouter.SendOutput, SettingsManager.UserSettings, SettingsManager.UserDevices,
                    SettingsManager.SlotCreated, SettingsManager.SlotEnabled) = (sender, settings, devices, created, enabled);
            }
        }

        /// <summary>The frame written into a buffer is the frame the array
        /// form gives, byte for byte, with and without the centering
        /// tail.</summary>
        [Fact]
        public void TheWheelFrameIsTheSameWrittenIntoABuffer()
        {
            var tail = OutputEffectCodec.CenteringTail.From(new CenteringFrame { Level = -3000, SpringCoefficient = 7000, SpringSaturation = 9000 });
            Span<byte> buffer = stackalloc byte[OutputEffectCodec.WheelFrameMax];
            foreach (var centering in new[] { default, tail })
            {
                byte[] array = OutputEffectCodec.EncodeWheel(true, false, -1234, 567, 0x12345678, 8, 100, 5000, -5000, 10, 20,
                    9000, 8000, 77, 900, 0x1F, true, true, centering);
                int length = OutputEffectCodec.EncodeWheel(buffer, true, false, -1234, 567, 0x12345678, 8, 100, 5000, -5000, 10, 20,
                    9000, 8000, 77, 900, 0x1F, true, true, centering);
                Assert.Equal(array, buffer[..length].ToArray());
                Assert.True(OutputEffectCodec.TryDecode(array, out var decoded));
                Assert.Equal(-1234, decoded.Wheel.Force);
                Assert.Equal(centering.Level, decoded.Wheel.Centering.Level);
            }
        }
    }
}
