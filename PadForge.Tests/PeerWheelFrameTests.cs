using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
            using var still = new StillLinkClock();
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
            var frames = new List<OutputEffectCodec.WheelFrame>();
            OnAnotherPc(new UserDevice { VendorId = 0x044F, ProdId = 0xB66E },
                new PadSetting { RotationRange = "540", AutoCenterStrength = "0", WheelRpmLeds = "0" },
                effect => { if (effect.Wheel.Period != 0) frames.Add(effect.Wheel); },
                (game, pass) =>
            {
                void PlayOn()
                {
                    for (long end = Environment.TickCount64 + 60; Environment.TickCount64 < end; Thread.Sleep(5)) pass();
                }
                game.Sine(5000);
                PlayOn();
                var wave = Assert.Single(frames);
                Assert.Equal((FfbEffectTypes.Sine, (short)16383, 100), (wave.Effect, wave.Peak, wave.Period));

                game.Sine(2500);
                PlayOn();
                Assert.Equal(2, frames.Count);
                Assert.Equal(8191, frames[1].Peak);

                game.Sine(2500, 9000, offset: 3000);
                PlayOn();
                Assert.Equal(3, frames.Count);
                Assert.Equal((8191, new WavePlacement(9000, 0, 9830)), (frames[2].Peak, frames[2].Placement));
            });
        }

        /// <summary>A Logitech and a Fanatec wheel run no wave, so the PC they
        /// are on plays it, and each frame tells that PC the wave behind its
        /// level. A PC with an earlier version reads the level alone, and it
        /// gets a new one each 16 ms. A Thrustmaster runs the wave itself, and
        /// its rumble goes there as its levels.</summary>
        [Theory]
        [InlineData(0x046D, 0xC24F, false)]
        [InlineData(0x046D, 0xC24F, true)]
        [InlineData(0x0EB7, 0x0020, false)]
        [InlineData(0x0EB7, 0x0020, true)]
        [InlineData(0x044F, 0xB66E, true)]
        public void AWaveGoesWithItsLevels(int vendor, int product, bool rumble)
        {
            var frames = new List<OutputEffectCodec.WheelFrame>();
            const long Start = 96_000;
            long ms = Start;
            EffectClock.ForTest = () => ms;
            try
            {
                var wheel = new UserDevice { VendorId = (ushort)vendor, ProdId = (ushort)product };
                OnAnotherPc(wheel, new PadSetting { RotationRange = "540", AutoCenterStrength = "0", WheelRpmLeds = "0" },
                    effect => frames.Add(effect.Wheel), (game, pass, manager) =>
                {
                    // A rumble is no effect of the game's, whose pass would take it back.
                    var force = typeof(InputManager).GetMethod("ApplyForceFeedback", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    if (rumble) manager.VibrationStates[0] = new Vibration(0, 65535);
                    else game.Sine(5000, 9000, offset: 3000, period: 50);
                    for (; ms < Start + 64; ms++)
                    {
                        if (rumble) force.Invoke(manager, new object[] { wheel });
                        else pass();
                    }
                    Assert.Equal(4, frames.Count);
                    Assert.Equal(4, frames.Select(frame => frame.Force).Distinct().Count());
                    var wave = vendor == 0x044F ? default
                        : rumble ? new WheelWave(32767, FfbEffectTypes.Sine, 40, default)
                        : new WheelWave(16383, FfbEffectTypes.Sine, 50, new WavePlacement(9000, 0, 9830));
                    Assert.All(frames, frame => Assert.Equal((wave, 0), (frame.Wave, (int)frame.Peak)));

                    frames.Clear();
                    manager.VibrationStates[0] = new Vibration();
                    game.Force(5000);
                    pass();
                    Assert.Equal(default, Assert.Single(frames).Wave);
                });
            }
            finally
            {
                EffectClock.ForTest = null;
            }
        }

        /// <summary>A Logitech wheel and an older Fanatec base keep eight bits
        /// of a force, so 256 levels in a row are one report to them. Their PC
        /// hears of the next step and of nothing in between. A direct drive base
        /// takes all sixteen bits. A force of the step around zero is not
        /// zero, which would stop the effect.</summary>
        [Theory]
        [InlineData(0x046D, 0xC24F, 1)]
        [InlineData(0x0EB7, 0x0004, 1)]
        [InlineData(0x0EB7, 0x0020, 3)]
        public void ALevelInTheStepTheWheelIsOn_IsNoNewFrame(int vendor, int product, int sent)
        {
            var levels = new List<short>();
            OnAnotherPc(new UserDevice { VendorId = (ushort)vendor, ProdId = (ushort)product },
                new PadSetting { RotationRange = "540", AutoCenterStrength = "0", WheelRpmLeds = "0" },
                effect => { if (levels.Count == 0 || levels[^1] != effect.Wheel.Force) levels.Add(effect.Wheel.Force); },
                (game, pass) =>
            {
                short Wire(short level) => (short)(WheelCenteringWriter.WireForce((ushort)vendor, (ushort)product, level) >> (sent == 1 ? 0 : 8));
                foreach (short magnitude in new short[] { 5020, 5040, 5060 })
                {
                    game.Force(magnitude);
                    pass();
                }
                Assert.Equal(sent, levels.Count);
                Assert.Equal(Wire(16449), Wire(levels[0]));
                game.Force(6000);
                pass();
                Assert.Equal(sent + 1, levels.Count);
                Assert.Equal(Wire(19660), Wire(levels[^1]));
                game.Force(5);
                pass();
                Assert.NotEqual(0, levels[^1]);
                Assert.Equal(Wire(16), Wire(levels[^1]));
                game.Force(0);
                pass();
                Assert.Equal(0, levels[^1]);
            });
        }

        /// <summary>The PC a stick is on plays a frame at full gain, so this
        /// PC's Overall Gain is in it: in a wave's strength and in the offset
        /// the wave swings around, alone and beside a spring.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AWaveGoesToAnotherPcWithTheOverallGain(bool spring)
        {
            Vibration sent = null;
            var info = new RemotePeerDeviceInfo { HasHaptic = true, InputDeviceType = InputDeviceType.Joystick };
            OnAnotherPc(new UserDevice { Device = new RemotePeerDevice(info) }, new PadSetting { ForceOverall = "50" },
                effect => sent = effect.Vibration, (game, pass) =>
            {
                game.Sine(6000, offset: 2000);
                if (spring) game.Spring(4000);
                pass();
                var (strength, placement) = spring ? (sent.Beside.Force.SignedMagnitude, sent.Beside.Force.WavePlacement)
                    : (sent.SignedMagnitude, sent.WavePlacement);
                Assert.Equal(1000, placement.Offset);
                Assert.Equal(3000, strength);
            });
        }

        /// <summary>This PC's Overall Gain is in the limits of a spring that
        /// goes to a stick on another PC, as it is in the spring's
        /// strength.</summary>
        [Fact]
        public void ASpringsLimitGoesToAnotherPcWithTheOverallGain()
        {
            Vibration sent = null;
            var info = new RemotePeerDeviceInfo { HasHaptic = true, InputDeviceType = InputDeviceType.Joystick };
            OnAnotherPc(new UserDevice { Device = new RemotePeerDevice(info) }, new PadSetting { ForceOverall = "50" },
                effect => sent = effect.Vibration, (game, pass) =>
            {
                game.Condition(8, 9000, limit: 4000);
                pass();
                var axis = sent.ConditionAxes[0];
                Assert.Equal((4500, 2000, 2000), ((int)axis.PositiveCoefficient, (int)axis.PositiveSaturation, (int)axis.NegativeSaturation));
            });
        }

        private static UserDevice WheelThere() => new() { VendorId = 0x046D, ProdId = 0xC24F };
        private static PadSetting WheelSlot() => new() { RotationRange = "540", AutoCenterStrength = "40", WheelRpmLeds = "0" };

        /// <summary>The frame that stops a wheel on another PC has gone out
        /// when the link took it. One that the link did not take goes again,
        /// with the wheel's auto-center in it. It counted as sent, and the
        /// wheel kept its force.</summary>
        [Fact]
        public void AStopTheLinkDidNotTake_GoesAgain()
        {
            var frames = new List<OutputEffectCodec.WheelFrame>();
            OnAnotherPc(WheelThere(), WheelSlot(), effect => frames.Add(effect.Wheel), (game, pass) =>
            {
                game.Force(5000);
                pass();
                // The lowest of the levels that are one force to this wheel.
                Assert.Equal(16128, frames[^1].Force);
                int centering = frames[^1].Ac;
                Assert.NotEqual(0, centering);
                frames.Clear();

                // The wheel leaves its controller while the link takes nothing.
                SettingsManager.UserSettings = new SettingsCollection();
                var link = RemoteLinkOutputRouter.SendOutput;
                RemoteLinkOutputRouter.SendOutput = null;
                pass();
                RemoteLinkOutputRouter.SendOutput = link;
                for (var clock = Stopwatch.StartNew(); frames.Count == 0 && clock.ElapsedMilliseconds < 3000; Thread.Sleep(5)) pass();
                var stop = Assert.Single(frames);
                Assert.Equal((0, centering), (stop.Force, stop.Ac));
                for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 150; Thread.Sleep(5)) pass();
                Assert.Single(frames);
            });
        }

        /// <summary>PadForge behind another program, set to rest there, lets go
        /// of a wheel on another PC: one frame without a force, and the force
        /// again when PadForge is back in front.</summary>
        [Fact]
        public void BehindAnotherProgram_AWheelOnAnotherPcIsLetGoOnce()
        {
            var frames = new List<OutputEffectCodec.WheelFrame>();
            OnAnotherPc(WheelThere(), WheelSlot(), effect => frames.Add(effect.Wheel), (game, pass, manager) =>
            {
                game.Force(5000);
                pass();
                int centering = frames[^1].Ac;
                frames.Clear();
                manager.SuspendWhenBackground = true;
                manager.HostIsForeground = false;
                for (int i = 0; i < 3; i++) Assert.True(manager.ApplyFocusSuspension(() => { }, () => { }));
                Assert.Equal((0, centering), (Assert.Single(frames).Force, frames[0].Ac));
                manager.HostIsForeground = true;
                Assert.False(manager.ApplyFocusSuspension(() => { }, () => { }));
                pass();
                Assert.Equal(16128, frames[^1].Force);
            });
        }

        /// <summary>A Novint Falcon on another PC loses the game's force then
        /// and keeps the feel its slot gives it, as one on this PC
        /// does.</summary>
        [Fact]
        public void BehindAnotherProgram_AFalconOnAnotherPcKeepsItsFeel()
        {
            var frames = new List<(Vibration Vibration, OutputEffectCodec.FalconTail? Falcon)>();
            var info = new RemotePeerDeviceInfo { HasHaptic = true, InputDeviceType = InputDeviceType.NovintFalcon };
            OnAnotherPc(new UserDevice { Device = new RemotePeerDevice(info) }, new PadSetting { FalconSpring = "70" },
                effect => frames.Add((effect.Vibration, effect.Falcon)), (game, pass, manager) =>
            {
                game.Force(5000);
                pass();
                Assert.True(frames[^1].Vibration.HasDirectionalData);
                var feel = frames[^1].Falcon;
                Assert.True(feel is { Assigned: true, Spring: 70 });
                frames.Clear();
                manager.SuspendWhenBackground = true;
                manager.HostIsForeground = false;
                for (int i = 0; i < 3; i++) Assert.True(manager.ApplyFocusSuspension(() => { }, () => { }));
                var still = Assert.Single(frames);
                Assert.False(still.Vibration.HasDirectionalData);
                Assert.Equal(feel, still.Falcon);
            });
        }

        private static void OnAnotherPc(UserDevice device, PadSetting slot, Action<OutputEffectCodec.OutputEffect> sent,
            Action<FfbGame, Action> test)
            => OnAnotherPc(device, slot, sent, (game, pass, _) => test(game, pass));

        /// <summary>Plays a game on the first slot, which holds a device of
        /// another PC, and hands over each frame that goes to that PC.</summary>
        private static void OnAnotherPc(UserDevice device, PadSetting slot, Action<OutputEffectCodec.OutputEffect> sent,
            Action<FfbGame, Action, InputManager> test)
        {
            const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
            using var still = new StillLinkClock();
            string path = "peer://plays-here/" + Guid.NewGuid().ToString("N");
            var (sender, settings, devices, created, enabled) = (RemoteLinkOutputRouter.SendOutput, SettingsManager.UserSettings,
                SettingsManager.UserDevices, SettingsManager.SlotCreated, SettingsManager.SlotEnabled);
            var manager = new InputManager();
            try
            {
                RemoteLinkOutputRouter.Register(path, "plays-here", 0);
                RemoteLinkOutputRouter.SendOutput = (_, _, bytes) =>
                {
                    if (OutputEffectCodec.TryDecode(bytes, out var effect)) sent(effect);
                };
                (device.InstanceGuid, device.DevicePath, device.IsOnline) = (Guid.NewGuid(), path, true);
                (device.ForceFeedbackState, device.InputState) = (new ForceFeedbackState(), new CustomInputState());
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserDevices.Items.Add(device);
                var setting = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 };
                setting.SetPadSetting(slot);
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserSettings.Items.Add(setting);
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
                SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
                typeof(InputManager).GetField("_running", Private)!.SetValue(manager, true);
                manager.SlotControllerTypes[0] = VirtualControllerType.Extended;
                manager.VibrationStates[0] = new Vibration();
                var game = new FfbGame();
                test(game, () =>
                {
                    game.Play(manager.VibrationStates[0]);
                    typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!.Invoke(manager, new object[] { device });
                }, manager);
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
