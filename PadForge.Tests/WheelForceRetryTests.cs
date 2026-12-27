using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;

namespace PadForge.Tests
{
    /// <summary>A wheel keeps the force it was last sent, so the force pass
    /// writes only what changed. A report the wheel refused never reached it: it
    /// does not count as sent, and after a short pause the wheel gets its whole
    /// state again, until it has taken all of it. So it does with the frames of
    /// a game on another PC, which come when something in them changes. The
    /// wheels here are a G29, a CSL DD and a T300RS, one for each
    /// writer.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WheelForceRetryTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly List<Rig> _rigs = new();

        public void Dispose()
        {
            foreach (var rig in _rigs) rig.Dispose();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
        }

        public static TheoryData<int, int> Wheels() => new()
        {
            { 0x046D, 0xC24F },
            { 0x0EB7, 0x0020 },
            { 0x044F, 0xB66E },
        };

        /// <summary>One wheel on the first controller, with a game's constant
        /// force, a rotation range and an auto-center of its own, and with a
        /// light still on from before the lights were turned off.</summary>
        private sealed class Rig : IDisposable
        {
            private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
            private static readonly MethodInfo Pass = typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!;

            private readonly InputManager _manager = new();
            private readonly InputService _link = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
            private readonly UserDevice _wheel;
            private readonly ISdlInputDevice _shared;

            /// <summary>What the wheel took and what it was asked to take.</summary>
            public readonly List<string> Taken = new(), Asked = new();

            /// <summary>Whether the wheel takes the write with this number,
            /// counted from the last <see cref="Forget"/>.</summary>
            public Func<int, bool> Takes = _ => true;

            public Rig(int vendor, int product, short force)
            {
                var id = Guid.NewGuid();
                string path = "test://wheel/" + id;
                _wheel = new UserDevice
                {
                    InstanceGuid = id,
                    DevicePath = path,
                    IsOnline = true,
                    VendorId = (ushort)vendor,
                    ProdId = (ushort)product,
                    ForceFeedbackState = new ForceFeedbackState(),
                    InputState = new CustomInputState(),
                };
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserDevices.Items.Add(_wheel);
                Assign();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
                SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
                Field("_running").SetValue(_manager, true);
                _manager.SlotControllerTypes[0] = VirtualControllerType.Xbox;
                ((ConcurrentDictionary<string, int>)Field("_appliedLeds").GetValue(_manager)!)[path] = 5;
                Force(force);

                typeof(InputService).GetField("_inputManager", Private)!.SetValue(_link, _manager);
                var settings = typeof(InputService).GetField("_remoteWheelOneShot", Private)!;
                settings.SetValue(_link, Activator.CreateInstance(settings.FieldType));
                _shared = DispatchProxy.Create<ISdlInputDevice, SharedWheel>();
                ((SharedWheel)_shared).Row = _wheel;
            }

            private static FieldInfo Field(string name) => typeof(InputManager).GetField(name, Private)!;

            public void Dispose()
            {
                Field("_running").SetValue(_manager, false);
                PeerLeaves();
                WheelCenteringWriter.ResetDevice(_wheel.DevicePath);
                LogitechRawHidWriter.ResetDevice(_wheel.DevicePath);
                ThrustmasterRawHidWriter.ResetDevice(_wheel.DevicePath);
            }

            private void Assign()
            {
                var setting = new UserSetting { InstanceGuid = _wheel.InstanceGuid, MapTo = 0 };
                setting.SetPadSetting(new PadSetting { RotationRange = "540", AutoCenterStrength = "40", WheelRpmLeds = "0" });
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserSettings.Items.Add(setting);
            }

            /// <summary>Takes the wheel off its controller.</summary>
            public void Unassign() => SettingsManager.UserSettings = new SettingsCollection();

            /// <summary>The game's force, to the side.</summary>
            public void Force(short level) => _manager.VibrationStates[0] = new Vibration
            {
                HasDirectionalData = true,
                EffectType = FfbEffectTypes.Const,
                SignedMagnitude = level,
                Direction = 8192,
                DeviceGain = 255,
            };

            public void Forget()
            {
                Taken.Clear();
                Asked.Clear();
            }

            private bool Write(string path, byte[] report)
            {
                string text = Convert.ToHexString(report);
                Asked.Add(text);
                if (!Takes(Asked.Count - 1)) return false;
                Taken.Add(text);
                return true;
            }

            /// <summary>One pass of the poll thread.</summary>
            public void Run()
            {
                using (RawHidOutput.CaptureForTest(Write)) Pass.Invoke(_manager, new object[] { _wheel });
            }

            /// <summary>A frame of another PC's game, as the link hands it on:
            /// its force to the side, its range, its auto-center and its
            /// lights.</summary>
            public void FromPeer(short force)
            {
                var frame = new OutputEffectCodec.WheelFrame(hasCond: false, dir: true, ledValid: true, force: force, peak: 0,
                    pc: 0, nc: 0, off: 0, ac: 20000, period: 0, db: 0, ps: 0, ns: 0, condGain: 100, effect: FfbEffectTypes.Const,
                    rangeDeg: 540, ledMask: 5);
                var effect = new OutputEffectCodec.OutputEffect(OutputEffectCodec.Kind.Wheel, null, null, frame);
                lock (_wheel.OutputSync)
                    using (RawHidOutput.CaptureForTest(Write))
                        typeof(InputService).GetMethod("ApplyRemoteOutput", Private)!.Invoke(_link, new object[] { effect, _shared, _wheel, null, null });
            }

            /// <summary>Whether the wheel is left alone after a report it
            /// refused.</summary>
            public bool Rests => _manager.RemoteWheelRests(_wheel.DevicePath);

            /// <summary>The other PC lets the wheel go.</summary>
            public void PeerLeaves() => RemoteLinkOutputRouter.ReleaseDevice(_wheel.DevicePath);

            /// <summary>The engine stops.</summary>
            public void StopEngine()
            {
                using (RawHidOutput.CaptureForTest(Write))
                    typeof(InputManager).GetMethod("StopNativeWheels", Private)!.Invoke(_manager, null);
            }

            /// <summary>Passes until the condition holds, for three seconds
            /// at most.</summary>
            public void RunUntil(Func<bool> done)
            {
                var clock = Stopwatch.StartNew();
                while (!done() && clock.ElapsedMilliseconds < 3000)
                {
                    Thread.Sleep(2);
                    Run();
                }
            }

            /// <summary>Passes for a time.</summary>
            public void RunFor(int milliseconds, Action before = null)
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < milliseconds)
                {
                    before?.Invoke();
                    Run();
                    Thread.Sleep(1);
                }
            }
        }

        private Rig Wheel(int vendor, int product, short force)
        {
            var rig = new Rig(vendor, product, force);
            _rigs.Add(rig);
            return rig;
        }

        /// <summary>The device of a wheel this PC shares.</summary>
        public class SharedWheel : DispatchProxy
        {
            internal UserDevice Row;

            protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
            {
                "get_InstanceGuid" => Row.InstanceGuid,
                "get_DevicePath" => Row.DevicePath,
                "get_VendorId" => Row.VendorId,
                "get_ProductId" => Row.ProdId,
                "get_GamepadHandle" => IntPtr.Zero,
                _ => throw new InvalidOperationException("An unexpected call: " + method.Name),
            };
        }

        /// <summary>A wheel on no controller here, which another PC plays
        /// on.</summary>
        private Rig LinkedWheel(int vendor, int product)
        {
            var rig = Wheel(vendor, product, 0);
            rig.Unassign();
            return rig;
        }

        /// <summary>The other PC sends a frame once. Whichever of its reports
        /// the wheel refuses, the wheel gets the whole frame after the
        /// pause.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void APeersFrameWithARefusedReport_GoesToTheWheelAgain(int vendor, int product)
        {
            var healthy = LinkedWheel(vendor, product);
            healthy.FromPeer(20000);
            var whole = new List<string>(healthy.Taken);
            Assert.True(whole.Count > 3, "The wheel got " + whole.Count + " reports.");
            healthy.RunFor(150);
            Assert.Equal(whole, healthy.Taken);

            var missing = new List<string>();
            for (int refused = 0; refused < whole.Count; refused++)
            {
                var rig = LinkedWheel(vendor, product);
                int number = refused;
                rig.Takes = write => write != number;
                rig.FromPeer(20000);
                rig.Takes = _ => true;
                rig.Forget();
                rig.RunUntil(() => rig.Taken.Count >= whole.Count);
                rig.RunFor(30);
                if (!whole.SequenceEqual(rig.Taken))
                    missing.Add("Report " + refused + " refused: " + rig.Taken.Count + " of " + whole.Count + " sent again.");
            }
            Assert.True(missing.Count == 0, string.Join("\n", missing));
        }

        /// <summary>Frames that come while the wheel is left alone wait, and
        /// the newest takes the place of the others.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void InThePause_TheNewestOfAPeersFramesWaits(int vendor, int product)
        {
            var healthy = LinkedWheel(vendor, product);
            healthy.FromPeer(-9000);
            var newest = new List<string>(healthy.Taken);

            var rig = LinkedWheel(vendor, product);
            rig.Takes = _ => false;
            var clock = Stopwatch.StartNew();
            rig.FromPeer(20000);
            Assert.Single(rig.Asked);
            rig.FromPeer(8000);
            rig.FromPeer(-9000);
            if (clock.ElapsedMilliseconds < 80) Assert.Single(rig.Asked);

            rig.Takes = _ => true;
            rig.Forget();
            rig.RunUntil(() => rig.Taken.Count >= newest.Count);
            rig.RunFor(150);
            Assert.Equal(newest, rig.Taken);
        }

        /// <summary>The next frame comes when the pause is over and before a
        /// pass has written the one that waits. The wheel gets the new one, and
        /// the old one does not come behind it.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void AfterThePause_ANewFrameTakesTheWaitingOnesPlace(int vendor, int product)
        {
            var healthy = LinkedWheel(vendor, product);
            healthy.FromPeer(-9000);
            var newest = new List<string>(healthy.Taken);

            var rig = LinkedWheel(vendor, product);
            rig.Takes = _ => false;
            rig.FromPeer(20000);
            Assert.True(rig.Rests);
            rig.Takes = _ => true;
            rig.Forget();
            Assert.True(SpinWait.SpinUntil(() => !rig.Rests, 5000));
            rig.FromPeer(-9000);
            rig.RunFor(150);
            Assert.Equal(newest, rig.Taken);
        }

        /// <summary>The other PC lets the wheel go before the wheel has taken
        /// its frame. The wheel gets its stop and not the old force.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void WhenThePeerLeaves_ItsRefusedFrameIsDropped(int vendor, int product)
        {
            var healthy = LinkedWheel(vendor, product);
            healthy.FromPeer(20000);
            string force = healthy.Taken[0];

            var rig = LinkedWheel(vendor, product);
            rig.Takes = _ => false;
            rig.FromPeer(20000);
            Assert.Equal(new[] { force }, rig.Asked);
            rig.PeerLeaves();
            rig.Takes = _ => true;
            rig.Forget();
            rig.RunUntil(() => rig.Taken.Count > 0);
            rig.RunFor(150);
            Assert.NotEmpty(rig.Taken);
            Assert.DoesNotContain(force, rig.Taken);
        }

        /// <summary>A wheel that takes nothing, while the other PC's game
        /// changes its force all the time, is asked about ten times a
        /// second.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void AWheelThatRefusesAPeersFramesForGood_IsAskedAfterEachPauseOnly(int vendor, int product)
        {
            var rig = LinkedWheel(vendor, product);
            rig.Takes = _ => false;
            short level = 1000;
            var clock = Stopwatch.StartNew();
            rig.RunFor(400, () => rig.FromPeer(level += 300));
            long most = clock.ElapsedMilliseconds / 90 + 2;
            Assert.True(rig.Asked.Count <= most, rig.Asked.Count + " reports in " + clock.ElapsedMilliseconds + " ms.");
            Assert.True(rig.Asked.Count >= 2, "The wheel was asked " + rig.Asked.Count + " times.");
        }

        /// <summary>Every report a wheel gets when PadForge takes it, with this
        /// force.</summary>
        private List<string> WholeState(int vendor, int product, short force)
        {
            var rig = Wheel(vendor, product, force);
            rig.Run();
            Assert.True(rig.Taken.Count > 3, "The wheel got " + rig.Taken.Count + " reports.");
            return new List<string>(rig.Taken);
        }

        /// <summary>The wheel refuses the report of a force that changed, and
        /// the force then holds still.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void ARefusedForce_ReachesTheWheelAfterAPause(int vendor, int product)
        {
            var whole = WholeState(vendor, product, 20000);
            var rig = Wheel(vendor, product, 8000);
            rig.Run();
            rig.Forget();
            rig.Force(20000);
            rig.Takes = _ => false;
            var clock = Stopwatch.StartNew();
            rig.Run();
            Assert.Single(rig.Asked);

            // No report for every pass: the wheel is left alone for a while.
            rig.Run();
            rig.Run();
            if (clock.ElapsedMilliseconds < 80) Assert.Single(rig.Asked);

            rig.Takes = _ => true;
            rig.Forget();
            rig.RunUntil(() => rig.Taken.Count >= whole.Count);
            Assert.Equal(whole, rig.Taken);

            // The wheel holds it all now.
            rig.RunFor(250);
            Assert.Equal(whole, rig.Taken);
        }

        /// <summary>Whichever report of its first state the wheel refuses, it
        /// gets the whole state after the pause: the force, the range, the
        /// auto-center, the centering effects and the lights.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void ARefusedReport_BringsTheWholeStateAgain(int vendor, int product)
        {
            var whole = WholeState(vendor, product, 20000);
            var missing = new List<string>();
            for (int refused = 0; refused < whole.Count; refused++)
            {
                var rig = Wheel(vendor, product, 20000);
                int number = refused;
                rig.Takes = write => write != number;
                rig.Run();
                rig.Takes = _ => true;
                rig.Forget();
                rig.RunUntil(() => rig.Taken.Count >= whole.Count);
                rig.RunFor(30);
                if (!whole.SequenceEqual(rig.Taken))
                    missing.Add("Report " + refused + " refused: " + rig.Taken.Count + " of " + whole.Count + " sent again.");
            }
            Assert.True(missing.Count == 0, string.Join("\n", missing));
        }

        /// <summary>A wheel that takes nothing, while a game's force changes
        /// on every pass, is asked about ten times a second and not on every
        /// pass.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void AWheelThatRefusesForGood_IsAskedAfterEachPauseOnly(int vendor, int product)
        {
            var rig = Wheel(vendor, product, 8000);
            rig.Run();
            rig.Forget();
            rig.Takes = _ => false;
            short level = 1000;
            var clock = Stopwatch.StartNew();
            rig.RunFor(400, () => rig.Force(level += 300));
            long most = clock.ElapsedMilliseconds / 90 + 2;
            Assert.True(rig.Asked.Count <= most, rig.Asked.Count + " reports in " + clock.ElapsedMilliseconds + " ms.");
            Assert.True(rig.Asked.Count >= 2, "The wheel was asked " + rig.Asked.Count + " times.");
        }

        /// <summary>A wheel that leaves its controller gets its stop, also
        /// when it refuses the first one.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void ARefusedStop_IsSentAgain(int vendor, int product)
        {
            var healthy = Wheel(vendor, product, 20000);
            healthy.Run();
            healthy.Forget();
            healthy.Unassign();
            healthy.Run();
            var stop = new List<string>(healthy.Taken);
            Assert.NotEmpty(stop);
            healthy.RunFor(30);
            Assert.Equal(stop, healthy.Taken);

            var rig = Wheel(vendor, product, 20000);
            rig.Run();
            rig.Forget();
            rig.Unassign();
            rig.Takes = _ => false;
            rig.Run();
            Assert.NotEmpty(rig.Asked);
            rig.Takes = _ => true;
            rig.Forget();
            rig.RunUntil(() => rig.Taken.Count > 0);
            Assert.All(stop, report => Assert.Contains(report, rig.Taken));

            // Told once. The wheel then belongs to nobody.
            int told = rig.Taken.Count;
            rig.RunFor(250);
            Assert.Equal(told, rig.Taken.Count);
        }

        /// <summary>A wheel that refused its last force may still hold the one
        /// before it, so it gets a stop when its controller lets it go and
        /// when the engine stops.</summary>
        [Theory]
        [MemberData(nameof(Wheels))]
        public void AWheelWithARefusedForce_StillGetsItsStop(int vendor, int product)
        {
            foreach (bool engine in new[] { false, true })
            {
                var rig = Wheel(vendor, product, 8000);
                rig.Run();
                rig.Force(20000);
                rig.Takes = _ => false;
                rig.Run();
                rig.Takes = _ => true;
                rig.Forget();
                if (engine) rig.StopEngine();
                else
                {
                    rig.Unassign();
                    rig.RunUntil(() => rig.Taken.Count > 0);
                }
                Assert.True(rig.Taken.Count > 0, engine ? "The engine stopped." : "The wheel left its controller.");
            }
        }
    }
}
