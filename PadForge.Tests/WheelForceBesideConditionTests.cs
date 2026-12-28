using System;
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
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A wheel plays a game's steering force and the game's spring, damper and
    /// friction at once, each in a place of its own. A Logitech or a
    /// Thrustmaster wheel got the spring in the place of the force, so the
    /// steering force was not sent while one of them played, and the kind of
    /// the strongest effect stood for the spring's.
    /// <para>The expected reports are worked out from the drivers of these
    /// wheels. Logitech, new-lg4ff hid-lg4ff.c: four slots play side by side,
    /// the constant force in the first and a condition effect in each of the
    /// others (lg4ff_init_slots, lg4ff_timer), and lg4ff_update_slot makes the
    /// command. Its first byte is the slot's bit and the op: 1 starts, 0x0C
    /// changes, 3 stops. Thrustmaster, hid-tmff2 hid-tmt300rs.c: every effect
    /// has an id and plays until it is stopped (t300rs_upload_constant,
    /// t300rs_update_constant, t300rs_upload_condition, t300rs_play_effect,
    /// t300rs_stop_effect).</para>
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WheelForceBesideConditionTests : IDisposable
    {
        // A force of 5000 and one of -3000 to the side: 16383 and -9830 of 32767.
        private const string LgForce = "001100BF00000000", LgForceBack = "001C005900000000",
            TmForce = "6000016AFF1F0000000000000000004FFFFF0000000000FFFF",
            TmForceBack = "6000016ACDEC00000000000000000045FFFF0000", TmPlay = "60000189410000";

        // What a wheel gets once: 540 degrees, no auto-center.
        private static readonly string[] LgSettings = { "00F8811C02000000", "00F5000000000000" };
        private static readonly string[] TmSettings = { "600811907E", "6008040100", "6008030000" };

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

        /// <summary>A wheel on an Extended controller, and the game that
        /// plays on it.</summary>
        private sealed class Rig : FfbGame, IDisposable
        {
            private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

            private readonly InputManager _manager = new();
            private readonly InputService _link = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
            private readonly UserDevice _wheel;
            private readonly ISdlInputDevice _shared;
            private readonly List<string> _sent = new();
            private int _asked;
            private Vibration _rumble;

            /// <summary>Whether the wheel takes the report with this number,
            /// counted from the start.</summary>
            public Func<int, bool> Takes = _ => true;

            /// <summary>What becomes of a report that is sent without a wait,
            /// where that is more than a yes or a no, and whether the last one
            /// got lost on its way.</summary>
            public Func<RawHidOutput.Started> Starts;
            public bool Lost;

            /// <summary>Those of the last reports that were sent without a
            /// wait.</summary>
            public readonly List<string> Started = new();

            public Rig(int vendor, int product, int autoCenter, int overall)
            {
                var id = Guid.NewGuid();
                _wheel = new UserDevice
                {
                    InstanceGuid = id,
                    DevicePath = "test://wheel/" + id,
                    IsOnline = true,
                    VendorId = (ushort)vendor,
                    ProdId = (ushort)product,
                    ForceFeedbackState = new ForceFeedbackState(),
                    InputState = new CustomInputState(),
                };
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserDevices.Items.Add(_wheel);
                var setting = new UserSetting { InstanceGuid = id, MapTo = 0 };
                setting.SetPadSetting(new PadSetting
                {
                    RotationRange = "540", AutoCenterStrength = autoCenter.ToString(), WheelRpmLeds = "0", ForceOverall = overall.ToString(),
                });
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserSettings.Items.Add(setting);
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
                SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
                typeof(InputManager).GetField("_running", Private)!.SetValue(_manager, true);
                _manager.SlotControllerTypes[0] = VirtualControllerType.Extended;
                _manager.VibrationStates[0] = new Vibration();

                typeof(InputService).GetField("_inputManager", Private)!.SetValue(_link, _manager);
                var once = typeof(InputService).GetField("_remoteWheelOneShot", Private)!;
                once.SetValue(_link, Activator.CreateInstance(once.FieldType));
                _shared = DispatchProxy.Create<ISdlInputDevice, SharedWheel>();
                ((SharedWheel)_shared).Row = _wheel;
            }

            public void Dispose()
            {
                typeof(InputManager).GetField("_running", Private)!.SetValue(_manager, false);
                RemoteLinkOutputRouter.ReleaseDevice(_wheel.DevicePath);
                WheelCenteringWriter.ResetDevice(_wheel.DevicePath);
                LogitechRawHidWriter.ResetDevice(_wheel.DevicePath);
                ThrustmasterRawHidWriter.ResetDevice(_wheel.DevicePath);
            }

            private List<string> Sent(Action act)
            {
                _sent.Clear();
                Started.Clear();
                using (RawHidOutput.CaptureForTest((_, report) =>
                       {
                           if (!Takes(_asked++)) return false;
                           _sent.Add(Convert.ToHexString(report));
                           return true;
                       }, (_, report) =>
                       {
                           var start = Starts?.Invoke() ?? (Takes(_asked++) ? RawHidOutput.Started.Taken : RawHidOutput.Started.Refused);
                           if (start != RawHidOutput.Started.Taken) return start;
                           _sent.Add(Convert.ToHexString(report));
                           Started.Add(_sent[^1]);
                           return start;
                       }, _ => Lost))
                    act();
                return new List<string>(_sent);
            }

            /// <summary>A game that shakes the controller with its two motors
            /// and plays no effect.</summary>
            public void Rumble(ushort heavy, ushort light) => _rumble = new Vibration(heavy, light);

            /// <summary>What one pass of the poll thread sends the
            /// wheel.</summary>
            public List<string> Pass() => Sent(() =>
            {
                if (_rumble != null) _manager.VibrationStates[0] = _rumble;
                else Play(_manager.VibrationStates[0]);
                typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!.Invoke(_manager, new object[] { _wheel });
            });

            public List<string> StopEngine()
                => Sent(() => typeof(InputManager).GetMethod("StopNativeWheels", Private)!.Invoke(_manager, null));

            /// <summary>Takes the wheel off its controller.</summary>
            public void Unassign() => SettingsManager.UserSettings = new SettingsCollection();

            public string Path => _wheel.DevicePath;

            /// <summary>What a pass sends the wheel that finds PadForge behind
            /// another program, set to rest there, or in front again.</summary>
            public List<string> Behind(bool behind = true) => Sent(() =>
            {
                _manager.SuspendWhenBackground = true;
                _manager.HostIsForeground = !behind;
                Assert.Equal(behind, _manager.ApplyFocusSuspension(() => { }, () => { }));
            });

            /// <summary>What a frame from another PC's game makes this PC
            /// send the wheel.</summary>
            public List<string> FromPeer(byte[] frame) => Sent(() =>
            {
                Assert.True(OutputEffectCodec.TryDecode(frame, out var effect));
                lock (_wheel.OutputSync)
                    typeof(InputService).GetMethod("ApplyRemoteOutput", Private)!.Invoke(_link, new object[] { effect, _shared, _wheel, null, null });
            });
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

        private const int Logitech = 0x046D, G29 = 0xC24F, G27 = 0xC29B, Thrustmaster = 0x044F, T300 = 0xB66E,
            Fanatec = 0x0EB7, CslDd = 0x0020;

        private Rig Wheel(int vendor, int product, int autoCenter = 0, int overall = 100)
        {
            var rig = new Rig(vendor, product, autoCenter, overall);
            _rigs.Add(rig);
            return rig;
        }

        private static string[] Join(params object[] parts)
            => parts.SelectMany(p => p is string s ? new[] { s } : (string[])p).ToArray();

        // ── What each wheel is told, from its driver ──

        /// <summary>t300rs_upload_condition: a header with the id plus one
        /// and 0x64, both coefficients, no dead band, the limits, eight fixed
        /// bytes, the limits' maximum, the type (6 for a spring, 7 for the
        /// rest) and a timing without an end.</summary>
        private static string TmCondition(int id, string coefficient, string limit, int type)
            => "60000" + (id + 1) + "64" + coefficient + coefficient + "00000000" + limit + limit + "FEFFFEFFFEFFFEFF"
                + limit + limit + "0" + type + "4FFFFF0000000000FFFF";

        private static string[] TmStarts(int id, string condition) => new[] { condition, "60000" + (id + 1) + "89410000" };
        private static string Stop(bool logitech, int place)
            => logitech ? "00" + ((0x10 << place) | 3).ToString("X2") + "000000000000" : "60000" + (place + 1) + "8900";

        private static string Spring(bool logitech, int coefficient, bool playing)
            => logitech ? (playing ? "002C" : "0021") + (coefficient == 6000 ? "0B80808800FF" : "0B80802200FF")
                : TmCondition(1, coefficient == 6000 ? "CC4C" : "9919", "A66A", 6);

        private static string[] SpringStarts(bool logitech, int coefficient)
            => logitech ? new[] { Spring(true, coefficient, false) } : TmStarts(1, Spring(false, coefficient, false));

        /// <summary>A force without a spring, a damper or a friction, the
        /// common case, goes out as in version 6.1.4, byte for byte. This list
        /// was recorded before the wheels got the two at once.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Logitech, G27)]
        [InlineData(Thrustmaster, T300)]
        public void AForceAlone_GoesOutAsBefore(int vendor, int product)
        {
            bool lg = vendor == Logitech;
            var rig = Wheel(vendor, product);
            rig.Force(5000);
            Assert.Equal(lg
                ? Join(LgForce, LgSettings, Stop(true, 1), Stop(true, 2), Stop(true, 3))
                : Join(TmForce, TmPlay, TmSettings, Stop(false, 1), Stop(false, 2), Stop(false, 3), Stop(false, 4)), rig.Pass());
            Assert.Empty(rig.Pass());

            rig.Force(-3000);
            Assert.Equal(new[] { lg ? LgForceBack : TmForceBack }, rig.Pass());
            rig.EndForce();
            Assert.Equal(new[] { Stop(lg, 0) }, rig.Pass());
            Assert.Empty(rig.Pass());

            rig.Force(5000);
            Assert.Equal(lg ? Join(LgForce) : Join(TmForce, TmPlay), rig.Pass());
            Assert.Equal(new[] { Stop(lg, 0) }, rig.StopEngine());
        }

        /// <summary>A game that steers by changing the strength of a force that
        /// plays, without another start: Windows writes that strength without
        /// the effect's number and nothing after it. A G27 got none of
        /// it.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Logitech, G27)]
        [InlineData(Thrustmaster, T300)]
        public void AForceChangedWhileItPlays_IsFelt(int vendor, int product)
        {
            bool lg = vendor == Logitech;
            var rig = Wheel(vendor, product);
            rig.Send(0x15, new byte[] { 0, 0, 0 });
            rig.Send(0x11, Convert.FromHexString("0101FFFF000000000000FFFF04FF1F0000FFFFFFFF"));
            rig.Send(0x1A, new byte[] { 1, 1, 1 });
            Assert.DoesNotContain(lg ? LgForce : TmForce, rig.Pass());

            rig.Send(0x15, new byte[] { 0, 0x88, 0x13 });
            Assert.Equal(lg ? Join(LgForce) : Join(TmForce, TmPlay), rig.Pass());
            rig.Send(0x15, new byte[] { 0, 0x48, 0xF4 });
            Assert.Equal(new[] { lg ? LgForceBack : TmForceBack }, rig.Pass());
            rig.Send(0x15, new byte[] { 0, 0, 0 });
            Assert.Equal(new[] { Stop(lg, 0) }, rig.Pass());
        }

        /// <summary>So does a waveform on a Thrustmaster, which runs it
        /// itself (t300rs_upload_periodic).</summary>
        [Fact]
        public void AWaveformAlone_GoesOutAsBefore()
        {
            var rig = Wheel(Thrustmaster, T300);
            rig.Sine(5000);
            Assert.Equal(new[] { "6000016BFF3F00000000640000800000000000000000034FFFFF0000000000FFFF", TmPlay }, rig.Pass().Take(2));
            rig.EndForce();
            Assert.Equal(new[] { Stop(false, 0) }, rig.Pass());
        }

        /// <summary>A Thrustmaster is told where in its cycle a wave begins,
        /// 32677 for a whole turn (t300rs_calculate_periodic_values), and a new
        /// phase changes the wave that plays (t300rs_update_periodic).</summary>
        [Fact]
        public void AWaveformsPhase_ReachesTheWheelThatRunsIt()
        {
            var rig = Wheel(Thrustmaster, T300);
            rig.Sine(5000, phase: 9000);
            Assert.Equal(new[] { "6000016BFF3F0000E91F640000800000000000000000034FFFFF0000000000FFFF", TmPlay }, rig.Pass().Take(2));
            // The wheel runs the wave, so nothing goes out while it goes on.
            for (long end = Environment.TickCount64 + 60; Environment.TickCount64 < end; Thread.Sleep(5))
                Assert.Empty(rig.Pass());
            rig.Sine(5000, phase: 27000);
            Assert.Equal(new[] { "6000016E0FFF3F0000BB5F640000000000000000000345FFFF0000" }, rig.Pass());
        }

        /// <summary>A wave to the other side is half a turn further, since the
        /// wheel takes positive magnitudes only.</summary>
        [Theory]
        [InlineData(0, "D23F")]
        [InlineData(9000, "BB5F")]
        [InlineData(27000, "E91F")]
        public void AWaveformToTheOtherSide_IsHalfATurnFurther(int phase, string onTheWire)
        {
            var rig = Wheel(Thrustmaster, T300);
            rig.Sine(5000, (ushort)phase, direction: 24576);
            Assert.Equal("6000016BFF3F0000" + onTheWire + "640000800000000000000000034FFFFF0000000000FFFF", rig.Pass()[0]);
        }

        /// <summary>The steady force a wave swings around goes in the same
        /// report (t300rs_packet_periodic, periodic_offset). It gets the room
        /// the wave leaves it, since the wheel misbehaves past its range
        /// (t300rs_calculate_periodic_values). A new offset changes the wave
        /// that plays.</summary>
        [Theory]
        [InlineData(3000, 8192, "6626", "0000")]
        [InlineData(-3000, 8192, "9AD9", "0000")]
        [InlineData(3000, 24576, "9AD9", "D23F")]
        [InlineData(9000, 8192, "0040", "0000")]
        public void AWaveformsOffset_ReachesTheWheelThatRunsIt(int offset, int direction, string onTheWire, string begin)
        {
            var rig = Wheel(Thrustmaster, T300);
            rig.Sine(5000, direction: (ushort)direction);
            rig.Pass();
            rig.Sine(5000, direction: (ushort)direction, offset: (short)offset);
            Assert.Equal(new[] { "6000016E0FFF3F" + onTheWire + begin + "640000000000000000000345FFFF0000" }, rig.Pass());
            for (long end = Environment.TickCount64 + 60; Environment.TickCount64 < end; Thread.Sleep(5))
                Assert.Empty(rig.Pass());
            rig.EndForce();
            rig.Pass();
            rig.Sine(5000, direction: (ushort)direction, offset: (short)offset);
            Assert.Equal("6000016BFF3F" + onTheWire + begin + "640000800000000000000000034FFFFF0000000000FFFF", rig.Pass()[0]);
        }

        /// <summary>A Logitech and a Fanatec run no wave, so they get it as
        /// one level after the other, and each level is the wave's at its own
        /// time: 10, 30 and 60 swings a second go on the wheel as they are. The
        /// open drivers take a level each 2 ms (new-lg4ff hid-lg4ff.c and
        /// hid-fanatecff hid-ftecff.c, DEFAULT_TIMER_PERIOD). What the wheel
        /// holds after a pass is compared with the wave between 4 ms before the
        /// pass and 1 ms after it, so a pass that this PC held up counts for no
        /// more than it is. The clock of the effects counts whole ms, which puts
        /// a wave up to one ahead.</summary>
        [Theory]
        [InlineData(Logitech, G29, 100)]
        [InlineData(Logitech, G29, 33)]
        [InlineData(Logitech, G29, 17)]
        [InlineData(Fanatec, CslDd, 100)]
        [InlineData(Fanatec, CslDd, 33)]
        [InlineData(Fanatec, CslDd, 17)]
        public void AWaveThatAWheelCannotRun_ReachesItAtItsOwnTime(int vendor, int product, int period)
        {
            var rig = Wheel(vendor, product);
            var clock = Stopwatch.StartNew();
            double Now() => clock.Elapsed.TotalMilliseconds;
            double before = Now();
            rig.Sine(10000, period: (uint)period);
            double started = Now(), held = 0;
            int levels = 0;
            var late = new List<string>();
            while (Now() < started + 400)
            {
                double from = Math.Max(0, Now() - started - 4);
                foreach (double level in rig.Pass().Select(report => LevelOf(vendor, report)).OfType<double>())
                {
                    held = level;
                    levels++;
                }
                double to = Now() - before + 1;
                var wave = Enumerable.Range(0, (int)((to - from) * 10) + 2)
                    .Select(i => Math.Sin(Math.Min(from + i * 0.1, to) * 2 * Math.PI / period)).ToArray();
                if (held < wave.Min() - 0.02 || held > wave.Max() + 0.02) late.Add($"{held:F2} at {to - 1:F1} ms");
                Thread.Sleep(0);
            }
            Assert.True(late.Count == 0, $"{late.Count} passes left the wheel at another level than the wave's, {levels} levels in 400 ms: "
                + string.Join(", ", late.Take(8)));
        }

        private static string ForceStop(int vendor) => vendor == Logitech ? Stop(true, 0) : "0103080000000000";

        /// <summary>The constant force a report gives the wheel, from -1 to 1,
        /// or null for any other report. It lies in the first slot: a byte with
        /// 0x80 in the middle, or two on the CSL DD.</summary>
        private static double? LevelOf(int vendor, string report)
        {
            if (report == ForceStop(vendor)) return 0;
            byte[] sent = Convert.FromHexString(report);
            if (vendor == Logitech) return (sent[1] & 0xF0) == 0x10 && sent[2] == 0 ? (sent[3] - 128) / 127.0 : null;
            return sent[1] >> 4 == 0 && sent[2] == 0x08 ? ((sent[4] << 8 | sent[3]) - 0x8000) / 32767.0 : null;
        }

        /// <summary>The clock of a game's effects, which stands until the test
        /// moves it.</summary>
        private sealed class EffectTime : IDisposable
        {
            public long Ms = 96_000;
            public EffectTime() => EffectClock.ForTest = () => Ms;
            public void Dispose() => EffectClock.ForTest = null;
        }

        /// <summary>Passes from one ms of a wave to another. The wheel gets a
        /// level each 2 ms and nothing in between, and no pass waits for one to
        /// arrive. A level in the middle of the swing is the wheel's neutral one
        /// and no stop, which would end the effect.</summary>
        private static void SwingsOn(Rig rig, EffectTime time, int vendor, int from, int to, double strength = 1, int period = 16)
        {
            for (int ms = from; ms <= to; ms++)
            {
                time.Ms++;
                var sent = rig.Pass();
                Assert.Equal(sent, rig.Started);
                if (ms % 2 != 0) Assert.Empty(sent);
                else
                {
                    Assert.NotEqual(ForceStop(vendor), Assert.Single(sent));
                    Assert.Equal(strength * Math.Sin(ms * 2 * Math.PI / period), LevelOf(vendor, sent[0])!.Value, 0.02);
                }
                Assert.Empty(rig.Pass());
            }
        }

        /// <summary>The first level of a wave is waited for, as any force is,
        /// and those that follow hold up no pass. A spring beside the wave
        /// stays as it is.</summary>
        [Theory]
        [InlineData(Logitech, G29, false)]
        [InlineData(Logitech, G29, true)]
        [InlineData(Fanatec, CslDd, false)]
        [InlineData(Fanatec, CslDd, true)]
        public void AWavesLevels_HoldUpNoPass(int vendor, int product, bool spring)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            if (spring) rig.Spring(6000);
            rig.Sine(10000, period: 16);
            Assert.Equal(0, Assert.Single(rig.Pass().Select(report => LevelOf(vendor, report)).OfType<double>()), 0.02);
            Assert.Empty(rig.Started);
            SwingsOn(rig, time, vendor, 1, 48);
            // The game makes it slower and weaker in the midst of a swing. The
            // pass behind that sends the level of the moment, which is the same.
            var report = new byte[11];
            report[0] = 1;
            BitConverter.GetBytes((short)5000).CopyTo(report, 1);
            BitConverter.GetBytes(24u).CopyTo(report, 7);
            rig.Send(0x14, report);
            var changed = rig.Pass();
            Assert.Equal(0, LevelOf(vendor, Assert.Single(changed))!.Value, 0.02);
            Assert.Equal(changed, rig.Started);
            SwingsOn(rig, time, vendor, 49, 96, strength: 0.5, period: 24);
        }

        /// <summary>A wheel with a level still on its way gets none behind it,
        /// and no pass waits for it. When it takes one again it gets the level
        /// of that moment, and none of those in between.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        public void AWheelStillTakingALevel_GetsTheNewestNext(int vendor, int product)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            rig.Sine(10000, period: 16);
            rig.Pass();
            int asked = 0;
            rig.Starts = () => { asked++; return RawHidOutput.Started.Busy; };
            for (int ms = 1; ms <= 5; ms++)
            {
                time.Ms++;
                Assert.Empty(rig.Pass());
            }
            Assert.Equal(4, asked);
            rig.Starts = null;
            Assert.Equal(1, LevelOf(vendor, Assert.Single(rig.Pass()))!.Value, 0.02);
            Assert.Single(rig.Started);
            Assert.Empty(rig.Pass());
        }

        /// <summary>A level that did not arrive leaves the wheel at the one
        /// before it. The next pass sends the level again and waits for
        /// it.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        public void ALevelThatDidNotArrive_GoesAgain(int vendor, int product)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            rig.Sine(10000, period: 16);
            rig.Pass();
            time.Ms += 4;
            var level = rig.Pass();
            Assert.Equal(1, LevelOf(vendor, Assert.Single(rig.Started))!.Value, 0.02);
            Assert.Empty(rig.Pass());
            rig.Lost = true;
            Assert.Equal(level, rig.Pass());
            Assert.Empty(rig.Started);
            Assert.Empty(rig.Pass());
        }

        /// <summary>A wheel that refuses a level gets nothing for the pause of
        /// any wheel that refuses a report, and then its whole
        /// state.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        public void ARefusedLevel_SendsTheWholeStateAfterThePause(int vendor, int product)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            rig.Sine(10000, period: 16);
            var whole = rig.Pass();
            rig.Takes = _ => false;
            time.Ms += 4;
            Assert.Empty(rig.Pass());
            rig.Takes = _ => true;
            List<string> again;
            for (var clock = Stopwatch.StartNew(); (again = rig.Pass()).Count == 0 && clock.ElapsedMilliseconds < 3000;) Thread.Sleep(5);
            Assert.Empty(rig.Started);
            Assert.Equal(whole.Where(report => LevelOf(vendor, report) == null), again.Where(report => LevelOf(vendor, report) == null));
            Assert.Equal(1, Assert.Single(again.Select(report => LevelOf(vendor, report)).OfType<double>()), 0.02);
        }

        /// <summary>However a wave or a rumble ends, the last the wheel hears is
        /// a stop, which is waited for, and nothing follows it: the game ends
        /// it, the wheel leaves its controller, the engine stops, or PadForge
        /// rests behind another program.</summary>
        [Theory]
        [InlineData(Logitech, G29, "game")]
        [InlineData(Logitech, G29, "controller")]
        [InlineData(Logitech, G29, "engine")]
        [InlineData(Logitech, G29, "rest")]
        [InlineData(Fanatec, CslDd, "game")]
        [InlineData(Fanatec, CslDd, "controller")]
        [InlineData(Fanatec, CslDd, "engine")]
        [InlineData(Fanatec, CslDd, "rest")]
        public void WhenAWaveEnds_TheWheelIsAtRest(int vendor, int product, string end)
        {
            foreach (bool rumble in new[] { false, true })
            {
                using var time = new EffectTime();
                var rig = Wheel(vendor, product);
                if (rumble) rig.Rumble(65535, 0);
                else rig.Sine(10000, period: 16);
                rig.Pass();
                for (int i = 0; i < 10; i++)
                {
                    time.Ms += 2;
                    rig.Pass();
                    Assert.Single(rig.Started);
                }

                if (end == "controller") rig.Unassign();
                if (end == "game" && rumble) rig.Rumble(0, 0);
                if (end == "game" && !rumble) rig.EndForce();
                time.Ms += 2;
                var last = end == "engine" ? rig.StopEngine() : end == "rest" ? rig.Behind() : rig.Pass();
                Assert.Empty(rig.Started);
                Assert.Equal(ForceStop(vendor), last.Last(report => LevelOf(vendor, report) != null));
                for (int i = 0; i < 10 && end != "engine"; i++)
                {
                    time.Ms += 2;
                    Assert.Empty(end == "rest" ? rig.Behind() : rig.Pass());
                }
            }
        }

        private static byte[] PeersWave(short strength, uint period = 16)
            => OutputEffectCodec.EncodeWheel(false, true, 0, 0, 0, FfbEffectTypes.Sine, (int)period, 0, 0, 0, 0, 0, 0, 100, 540, 0, false,
                wave: new WheelWave(strength, FfbEffectTypes.Sine, period, default));

        /// <summary>The wave of a game on another PC is played by the PC that has
        /// the wheel, from the one frame that starts it and as a wave of its own
        /// games. A frame that makes it slower and weaker does not begin it anew.
        /// It ends with the frame that says so, or with the link.</summary>
        [Theory]
        [InlineData(Logitech, G29, false)]
        [InlineData(Logitech, G29, true)]
        [InlineData(Fanatec, CslDd, false)]
        [InlineData(Fanatec, CslDd, true)]
        public void AWaveOfAnotherPcsGame_IsPlayedHere(int vendor, int product, bool linkEnds)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            rig.Unassign();
            Assert.Equal(0, Assert.Single(rig.FromPeer(PeersWave(32767)).Select(report => LevelOf(vendor, report)).OfType<double>()), 0.02);
            SwingsOn(rig, time, vendor, 1, 20);

            time.Ms += 2;
            Assert.Equal(0.5 * Math.Sin(22 * 2 * Math.PI / 24),
                Assert.Single(rig.FromPeer(PeersWave(16383, period: 24)).Select(report => LevelOf(vendor, report)).OfType<double>()), 0.02);
            SwingsOn(rig, time, vendor, 23, 48, strength: 0.5, period: 24);

            List<string> last;
            if (linkEnds)
            {
                RemoteLinkOutputRouter.ReleaseDevice(rig.Path);
                time.Ms += 2;
                last = rig.Pass();
            }
            else last = rig.FromPeer(OutputEffectCodec.EncodeWheel(false, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100, 540, 0, false));
            Assert.Empty(rig.Started);
            Assert.Equal(ForceStop(vendor), last.Last(report => LevelOf(vendor, report) != null));
            for (int i = 0; i < 10; i++)
            {
                time.Ms += 2;
                Assert.Empty(rig.Pass());
            }
        }

        /// <summary>A PC with an earlier version sends the wave's levels alone,
        /// and each is held until the next.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        public void ALevelOfAPcWithAnEarlierVersion_IsHeld(int vendor, int product)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            rig.Unassign();
            byte[] frame = OutputEffectCodec.EncodeWheel(false, true, 16383, 0, 0, FfbEffectTypes.Sine, 16, 0, 0, 0, 0, 0, 0, 100, 540, 0, false);
            Assert.Equal(0.5, Assert.Single(rig.FromPeer(frame).Select(report => LevelOf(vendor, report)).OfType<double>()), 0.02);
            for (int i = 0; i < 10; i++)
            {
                time.Ms += 2;
                Assert.Empty(rig.Pass());
            }
        }

        /// <summary>A wheel that refuses a level of another PC's wave gets the
        /// whole frame after the pause, and the wave goes on.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        public void ARefusedLevelOfAnotherPcsWave_WaitsAsAnyFrame(int vendor, int product)
        {
            using var time = new EffectTime();
            var rig = Wheel(vendor, product);
            rig.Unassign();
            var whole = rig.FromPeer(PeersWave(32767));
            rig.Takes = _ => false;
            time.Ms += 4;
            Assert.Empty(rig.Pass());
            rig.Takes = _ => true;
            List<string> again;
            for (var clock = Stopwatch.StartNew(); (again = rig.Pass()).Count == 0 && clock.ElapsedMilliseconds < 3000;) Thread.Sleep(5);
            Assert.Empty(rig.Started);
            Assert.Equal(whole.Where(report => LevelOf(vendor, report) == null), again.Where(report => LevelOf(vendor, report) == null));
            time.Ms += 4;
            Assert.Equal(1, LevelOf(vendor, Assert.Single(rig.Pass()))!.Value, 0.02);
            Assert.Single(rig.Started);
        }

        /// <summary>A Thrustmaster plays the wave of a game on another PC with
        /// the same phase and offset.</summary>
        [Fact]
        public void AWaveOnAnotherPc_KeepsItsPhaseAndItsOffset()
        {
            byte[] frame = OutputEffectCodec.EncodeWheel(false, true, 0, 16383, 0, FfbEffectTypes.Sine, 100, 0, 0, 0, 0, 0, 0, 100, 540, 0,
                false, placement: new WavePlacement(9000, 0, 9830));
            Assert.Equal(new[] { "6000016BFF3F6626E91F640000800000000000000000034FFFFF0000000000FFFF", TmPlay },
                Wheel(Thrustmaster, T300).FromPeer(frame).Take(2));
        }

        /// <summary>A spring starts, changes and ends beside the force, and
        /// the force changes and ends beside the spring. Each is written on its
        /// own, whichever of the two is the stronger, and nothing is written
        /// while neither changes.</summary>
        [Theory]
        [InlineData(Logitech, G29, 6000)]
        [InlineData(Logitech, G29, 2000)]
        [InlineData(Thrustmaster, T300, 6000)]
        [InlineData(Thrustmaster, T300, 2000)]
        public void AForceAndASpring_PlayAtOnce(int vendor, int product, int coefficient)
        {
            bool lg = vendor == Logitech;
            int other = coefficient == 6000 ? 2000 : 6000;
            var rig = Wheel(vendor, product);
            rig.Force(5000);
            rig.Pass();

            rig.Spring((short)coefficient);
            Assert.Equal(SpringStarts(lg, coefficient), rig.Pass());
            Assert.Empty(rig.Pass());
            rig.Force(-3000);
            Assert.Equal(new[] { lg ? LgForceBack : TmForceBack }, rig.Pass());
            // The other one of the two is the strongest now.
            rig.Spring((short)other);
            Assert.Equal(new[] { Spring(lg, other, playing: true) }, rig.Pass());

            // The spring ends first, and comes back.
            rig.EndSpring();
            Assert.Equal(new[] { Stop(lg, 1) }, rig.Pass());
            Assert.Empty(rig.Pass());
            rig.Spring((short)coefficient);
            Assert.Equal(SpringStarts(lg, coefficient), rig.Pass());

            // The force ends first.
            rig.EndForce();
            Assert.Equal(new[] { Stop(lg, 0) }, rig.Pass());
            Assert.Empty(rig.Pass());
            rig.EndSpring();
            Assert.Equal(new[] { Stop(lg, 1) }, rig.Pass());
            Assert.Empty(rig.Pass());
        }

        /// <summary>A wave too weak to be felt plays on the line of a steady
        /// force, with a spring beside the two. The wheel goes on with the
        /// force: a Logitech gets its level once more, a Fanatec has it
        /// already, and a Thrustmaster runs the wave around it.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        [InlineData(Thrustmaster, T300)]
        public void AWaveTooWeakToFeel_LeavesTheForceBesideASpring(int vendor, int product)
        {
            var rig = Wheel(vendor, product);
            rig.Force(5000);
            rig.Spring(6000);
            Assert.NotEmpty(rig.Pass());
            rig.Wave(0x04, 1, block: 6, gain: 127);
            Assert.Equal(vendor == Thrustmaster
                ? new[] { "6000016B0000FF3F0000640000800000000000000000034FFFFF0000000000FFFF", TmPlay }
                : vendor == Logitech ? new[] { "001C00BF00000000" } : Array.Empty<string>(), rig.Pass());
            Assert.Empty(rig.Pass());
        }

        /// <summary>A spring by itself has its own place too, and the force's
        /// place holds nothing.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Thrustmaster, T300)]
        public void ASpringAlone_LeavesTheForcesPlaceEmpty(int vendor, int product)
        {
            bool lg = vendor == Logitech;
            var rig = Wheel(vendor, product);
            rig.Spring(6000);
            Assert.Equal(lg
                ? Join(SpringStarts(true, 6000), Stop(true, 0), LgSettings, Stop(true, 2), Stop(true, 3))
                : Join(SpringStarts(false, 6000), Stop(false, 0), TmSettings, Stop(false, 2), Stop(false, 3), Stop(false, 4)), rig.Pass());
            Assert.Empty(rig.Pass());
            rig.EndSpring();
            Assert.Equal(new[] { Stop(lg, 1) }, rig.Pass());
            Assert.Empty(rig.Pass());
        }

        /// <summary>A damper and a friction play beside the force, both at
        /// once. A G27 runs a friction force of its own (0x0E). A G29 has none
        /// and takes a damper for it (0x0C), as lg4ff_play_effect makes it.</summary>
        [Theory]
        [InlineData(Logitech, G29, "00810C06000600FF")]
        [InlineData(Logitech, G27, "00810E6666FF0000")]
        [InlineData(Thrustmaster, T300, null)]
        public void AForceADamperAndAFriction_PlayAtOnce(int vendor, int product, string lgFriction)
        {
            bool lg = vendor == Logitech;
            var damper = lg ? new[] { "00410C07000700FF" } : TmStarts(2, TmCondition(2, "FF3F", "FC7F", 7));
            var friction = lg ? new[] { lgFriction } : TmStarts(3, TmCondition(3, "3233", "FC7F", 7));
            var rig = Wheel(vendor, product);
            rig.Force(5000);
            rig.Pass();

            rig.Damper(5000);
            rig.Friction(4000);
            Assert.Equal(Join(damper, friction), rig.Pass());
            Assert.Empty(rig.Pass());
            rig.EndDamper();
            Assert.Equal(new[] { Stop(lg, 2) }, rig.Pass());
            rig.EndForce();
            Assert.Equal(new[] { Stop(lg, 0) }, rig.Pass());
            rig.EndFriction();
            Assert.Equal(new[] { Stop(lg, 3) }, rig.Pass());
            Assert.Empty(rig.Pass());

            // A wheel resists an inertia as it does a damper, which goes first where both play.
            rig.Inertia(5000);
            Assert.Equal(damper, rig.Pass());
            rig.Damper(5000);
            Assert.Empty(rig.Pass());
        }

        /// <summary>Two effects of one kind that a game plays at once resist
        /// together. The drivers of these wheels play each of the two: a
        /// Logitech in a slot of its own (hid-lg4ff.c lg4ff_play_effect), a
        /// Thrustmaster under an id of its own (hid-tmt300rs.c
        /// t300rs_upload_condition). The wheel gets one with the strength and
        /// the limit of both, and what is left once one of the two
        /// ends.</summary>
        [Theory]
        [InlineData(8)]
        [InlineData(9)]
        [InlineData(10)]
        [InlineData(11)]
        public void TwoOfOneKind_ResistTogether(byte kind)
        {
            foreach (var (vendor, product) in new[] { (Logitech, G29), (Logitech, G27), (Thrustmaster, T300) })
            {
                string[] Played(Action<Rig> first, Action<Rig> then)
                {
                    var rig = Wheel(vendor, product);
                    first(rig);
                    var sent = rig.Pass();
                    then(rig);
                    return Join(sent.ToArray(), "then", rig.Pass().ToArray());
                }
                Assert.Equal(Played(rig => rig.Condition(kind, 6000, limit: 8000), rig => rig.Condition(kind, 2000, limit: 3000)),
                    Played(rig =>
                    {
                        rig.Condition(kind, 2000, limit: 3000);
                        rig.Condition(kind, 4000, limit: 5000, block: 7);
                    }, rig => rig.End(7)));
            }
        }

        /// <summary>Two springs with a center each pull the wheel, wherever it
        /// is, as hard as the two do together, and so do two whose dead bands
        /// are one, and two that each push from one side alone. Each is a
        /// strength to the right of its center and one to the left, the center
        /// and the dead band.</summary>
        [Theory]
        [InlineData("4000 4000 3000 0", "4000 4000 -3000 0")]
        [InlineData("6000 6000 2000 0", "2000 2000 -6000 0")]
        [InlineData("3000 3000 1000 2000", "5000 5000 1000 2000")]
        [InlineData("3000 0 -2000 0", "0 5000 -2000 0")]
        [InlineData("3000 0 4000 0", "0 5000 -2000 0")]
        [InlineData("2000 7000 0 0", "2000 1000 0 0")]
        public void TwoSprings_PullAsTheTwoDoTogether(string one, string other)
        {
            static short[] Numbers(string text) => text.Split(' ').Select(short.Parse).ToArray();
            static ConditionAxisData Plays(params string[] springs)
            {
                var game = new FfbGame();
                for (int i = 0; i < springs.Length; i++)
                    if (Numbers(springs[i]) is [var right, var left, var center, var dead])
                        game.Condition(8, right, block: (byte)(6 + i), left: left, center: center, dead: (ushort)dead);
                return game.Play(new Vibration()).Beside.Conditions.Spring;
            }
            // DICONDITION: past the dead band on one side of its center a spring pushes back, the harder the farther.
            static double Push(ConditionAxisData spring, int at)
            {
                double right = at - (spring.Offset + (double)spring.DeadBand), left = spring.Offset - (double)spring.DeadBand - at;
                return right > 0 ? -right * spring.PositiveCoefficient / 10000 : left > 0 ? left * spring.NegativeCoefficient / 10000 : 0;
            }
            var (first, second, both) = (Plays(one), Plays(other), Plays(one, other));
            for (int at = -10000; at <= 10000; at += 250)
                Assert.Equal(Push(first, at) + Push(second, at), Push(both, at), 2.0);
        }

        /// <summary>The game closes, the engine stops, or the wheel leaves its
        /// controller while everything plays: the wheel is told to stop each of
        /// the four, and keeps none.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Thrustmaster, T300)]
        public void WhenEverythingEnds_TheWheelKeepsNothing(int vendor, int product)
        {
            bool lg = vendor == Logitech;
            var stops = Enumerable.Range(0, 4).Select(place => Stop(lg, place)).ToArray();
            Rig Playing()
            {
                var rig = Wheel(vendor, product);
                rig.Force(5000);
                rig.Spring(6000);
                rig.Damper(5000);
                rig.Friction(4000);
                rig.Pass();
                return rig;
            }

            var closed = Playing();
            closed.Close();
            Assert.Equal(stops, closed.Pass());
            Assert.Empty(closed.Pass());
            Assert.Equal(stops, Playing().StopEngine());
            var left = Playing();
            left.Unassign();
            Assert.Equal(stops, left.Pass());
            Assert.Empty(left.Pass());
        }

        /// <summary>Whichever report of the whole state the wheel refuses, it
        /// gets all of it after the pause, the spring and the force
        /// both.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Thrustmaster, T300)]
        public void ARefusedReport_SendsTheForceAndTheSpringAgain(int vendor, int product)
        {
            Rig Playing()
            {
                var rig = Wheel(vendor, product);
                rig.Force(5000);
                rig.Spring(6000);
                return rig;
            }
            var whole = Playing().Pass();
            Assert.Contains(Spring(vendor == Logitech, 6000, playing: false), whole);
            for (int refused = 0; refused < whole.Count; refused++)
            {
                var rig = Playing();
                int number = refused;
                rig.Takes = report => report != number;
                Assert.Equal(whole.Take(refused), rig.Pass().Take(refused));
                List<string> again;
                var clock = Stopwatch.StartNew();
                do
                {
                    Thread.Sleep(5);
                    again = rig.Pass();
                } while (again.Count == 0 && clock.ElapsedMilliseconds < 3000);
                Assert.Equal(whole, again);
                Assert.Empty(rig.Pass());
            }
        }

        /// <summary>A spring by itself pushes a Fanatec base nowhere: beside
        /// it the base gets what it gets with no game. The spring's strength
        /// went to the base as a constant force to one side as well.</summary>
        [Fact]
        public void ASpringAlone_DoesNotPushAFanatecBase()
        {
            var still = Wheel(Fanatec, CslDd).Pass();
            var rig = Wheel(Fanatec, CslDd);
            rig.Spring(6000);
            var played = rig.Pass();
            Assert.Single(played.Except(still));
            Assert.Contains(still[0], played);
        }

        /// <summary>A game on another PC: the frame names its spring and the
        /// force beside it, and the owner's wheel plays both. A frame from a
        /// PC of an earlier version does not say whether its force is the
        /// spring's own strength, so that one is left out.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Thrustmaster, T300)]
        public void AWheelOnAnotherPc_PlaysTheForceAndTheSpring(int vendor, int product)
        {
            bool lg = vendor == Logitech;
            byte[] Frame(bool spring, bool saysForce, uint effect = FfbEffectTypes.Spring)
            {
                var frame = OutputEffectCodec.EncodeWheel(spring, true, 16383, 0, 0, effect, 0,
                    6000, 6000, 0, 0, 10000, 10000, 100, 540, 0, false);
                if (saysForce) frame[1] |= 16;
                return frame;
            }
            var force = lg ? new[] { LgForce } : new[] { TmForce, TmPlay };

            var rig = Wheel(vendor, product);
            Assert.Equal(Join(SpringStarts(lg, 6000), force), rig.FromPeer(Frame(true, saysForce: true)).Take(lg ? 2 : 4));
            var after = rig.FromPeer(Frame(false, saysForce: false, FfbEffectTypes.Const));
            Assert.Contains(Stop(lg, 1), after);
            Assert.DoesNotContain(Stop(lg, 0), after);

            var older = Wheel(vendor, product).FromPeer(Frame(true, saysForce: false));
            Assert.Equal(Join(SpringStarts(lg, 6000), Stop(lg, 0)), older.Take(lg ? 2 : 3));
        }

        /// <summary>A force from the front has no part to a side, and a side
        /// is all a wheel's one axis can play. The wheel gets what it gets
        /// without a force. It got a rumble's level, which shook it.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Fanatec, CslDd)]
        [InlineData(Thrustmaster, T300)]
        public void AForceFromTheFront_PushesNoWheel(int vendor, int product)
        {
            var still = Wheel(vendor, product).Pass();
            var rig = Wheel(vendor, product);
            rig.Force(8000, direction: 0);
            Assert.Equal(still, rig.Pass());
            for (long end = Environment.TickCount64 + 60; Environment.TickCount64 < end; Thread.Sleep(5))
                Assert.Empty(rig.Pass());
        }

        /// <summary>A wave that goes through zero pushes the wheel nowhere at
        /// that moment. It got a rumble's level there, a jerk at each half of
        /// the wave.</summary>
        [Fact]
        public void AWaveThatGoesThroughZero_DoesNotJerkTheWheel()
        {
            var rig = Wheel(Logitech, G29);
            for (int start = 0; start < 8; start++)
            {
                // Twenty seconds long, so its level is next to nothing for a while.
                rig.Sine(8000, phase: 18000, period: 20000);
                foreach (var report in rig.Pass().Where(r => r.StartsWith("0011") || r.StartsWith("001C")))
                    Assert.InRange(Convert.ToInt32(report.Substring(6, 2), 16), 0x78, 0x88);
            }
        }

        /// <summary>A Fanatec base has one place for a spring, which its own
        /// auto-center and a game's spring share. Once the game's is over for
        /// good, the user's is in it again. The base kept the game's
        /// spring.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AFanatecBase_HasItsOwnCenteringAgainAfterAGamesSpring(bool engineStops)
        {
            static string LastSpring(IEnumerable<string> sent) => sent.LastOrDefault(r => r.StartsWith("01110B"));
            var rig = Wheel(Fanatec, CslDd, autoCenter: 40);
            string own = LastSpring(rig.Pass());
            Assert.NotNull(own);
            rig.Spring(9000);
            Assert.NotEqual(own, LastSpring(rig.Pass()));
            List<string> end;
            if (engineStops) end = rig.StopEngine();
            else
            {
                rig.Unassign();
                end = rig.Pass();
            }
            Assert.Equal(own, LastSpring(end));
        }

        /// <summary>Overall Gain scales what a spring reaches at its limit as
        /// it scales the rest of it. A limit of 0 is none, so there the
        /// wheel's own is scaled.</summary>
        [Theory]
        [InlineData(4000, 100, "A82A")]
        [InlineData(4000, 50, "5415")]
        [InlineData(10000, 100, "A66A")]
        [InlineData(0, 100, "A66A")]
        [InlineData(0, 50, "5335")]
        public void TheOverallGain_ScalesASpringsLimit(int limit, int overall, string onTheWire)
        {
            var rig = Wheel(Thrustmaster, T300, overall: overall);
            rig.Condition(8, 9000, limit: (ushort)limit);
            Assert.Equal(onTheWire + onTheWire, rig.Pass().Single(r => r.StartsWith("60000264")).Substring(24, 8));
        }

        /// <summary>A saw from the other side goes down where it went up, at
        /// the same point of its cycle. Half a turn further, as for a wave that
        /// is the same both ways, it went on up from its middle.</summary>
        [Theory]
        [InlineData(FfbEffectTypes.SawUp, "05")]
        [InlineData(FfbEffectTypes.SawDown, "04")]
        public void ASawFromTheOtherSide_IsMirrored(uint type, string onTheWire)
        {
            var rig = Wheel(Thrustmaster, T300);
            rig.Wave((byte)type, 5000, phase: 9000, direction: 24576);
            Assert.Equal("6000016BFF3F0000E91F640000800000000000000000" + onTheWire + "4FFFFF0000000000FFFF", rig.Pass()[0]);
        }

        // ── PadForge behind another program, set to rest there ──

        /// <summary>The wheel lets go of a game's force and its spring when the
        /// rest begins, once, and has them again when PadForge is back in front.
        /// It pulled for as long as the other program was there.</summary>
        [Theory]
        [InlineData(Logitech, G29)]
        [InlineData(Thrustmaster, T300)]
        public void BehindAnotherProgram_TheWheelLetsGoOnce(int vendor, int product)
        {
            bool lg = vendor == Logitech;
            var rig = Wheel(vendor, product);
            rig.Force(5000);
            rig.Spring(6000);
            rig.Pass();

            Assert.Equal(new[] { Stop(lg, 0), Stop(lg, 1) }, rig.Behind());
            Assert.Empty(rig.Behind());
            Assert.Empty(rig.Behind(false));
            var back = rig.Pass();
            Assert.Contains(lg ? LgForce : TmForce, back);
            Assert.Contains(Spring(lg, 6000, playing: false), back);
            Assert.Empty(rig.Pass());
        }

        /// <summary>A Fanatec base lets go too, and keeps the user's own
        /// centering.</summary>
        [Fact]
        public void BehindAnotherProgram_AFanatecBaseKeepsItsOwnCentering()
        {
            var rig = Wheel(Fanatec, CslDd, autoCenter: 40);
            string own = rig.Pass().Last(r => r.StartsWith("01110B"));
            rig.Force(5000);
            rig.Spring(9000);
            rig.Pass();
            var rest = rig.Behind();
            Assert.Contains("0103080000000000", rest);
            Assert.Equal(own, rest.Last(r => r.StartsWith("01110B")));
            Assert.Empty(rig.Behind());
        }

        /// <summary>A stop that the wheel refuses goes out again after the
        /// pause, while PadForge rests.</summary>
        [Fact]
        public void BehindAnotherProgram_ARefusedStopGoesAgain()
        {
            var rig = Wheel(Logitech, G29);
            rig.Force(5000);
            rig.Pass();
            rig.Takes = _ => false;
            Assert.Empty(rig.Behind());
            rig.Takes = _ => true;
            List<string> again;
            var clock = Stopwatch.StartNew();
            do
            {
                Thread.Sleep(5);
                again = rig.Behind();
            } while (again.Count == 0 && clock.ElapsedMilliseconds < 3000);
            Assert.Contains(Stop(true, 0), again);
            Assert.Empty(rig.Behind());
        }

        /// <summary>A wheel that a game on another PC plays keeps its
        /// force.</summary>
        [Fact]
        public void BehindAnotherProgram_AWheelThatAnotherPcPlaysGoesOn()
        {
            var rig = Wheel(Logitech, G29);
            rig.Force(5000);
            rig.Pass();
            Assert.True(RemoteLinkOutputRouter.ClaimOutput(rig.Path));
            try
            {
                Assert.Empty(rig.Behind());
            }
            finally
            {
                RemoteLinkOutputRouter.ReleaseDevice(rig.Path);
            }
        }
    }

    /// <summary>A game that plays effects on an Extended controller through the
    /// reports of the controller's driver.</summary>
    internal class FfbGame
    {
        private readonly HMaestroFfbDecoder _game = new(null);

        /// <summary>What a pass takes from the game.</summary>
        public Vibration Play(Vibration into)
        {
            _game.Apply(into);
            return into;
        }

        /// <summary>An effect without an end, at full gain and to the
        /// side where nothing else is said.</summary>
        private void Effect(byte block, byte type, ushort direction = 8192, byte gain = 255)
        {
            var report = new byte[21];
            report[0] = block;
            report[1] = type;
            report[2] = report[3] = 0xFF;
            report[10] = gain;
            BitConverter.GetBytes(direction).CopyTo(report, 13);
            _game.OnHidOutput(0x11, report);
        }

        /// <summary>A spring (8), a damper (9), an inertia (10) or a friction
        /// (11), in the block of its kind where none is named.
        /// <paramref name="left"/> is the strength on the negative side where
        /// it is another one.</summary>
        public void Condition(byte type, short coefficient, int axes = 1, ushort limit = 10000, byte block = 0, short? left = null,
            short center = 0, ushort dead = 0)
        {
            if (block == 0) block = (byte)(type - 6);
            Effect(block, type);
            for (int axis = 0; axis < axes; axis++)
            {
                var report = new byte[14];
                report[0] = block;
                // The parameter block offset names the axis.
                report[1] = (byte)axis;
                BitConverter.GetBytes(center).CopyTo(report, 2);
                BitConverter.GetBytes(coefficient).CopyTo(report, 4);
                BitConverter.GetBytes(left ?? coefficient).CopyTo(report, 6);
                BitConverter.GetBytes(limit).CopyTo(report, 8);
                BitConverter.GetBytes(limit).CopyTo(report, 10);
                BitConverter.GetBytes(dead).CopyTo(report, 12);
                _game.OnHidOutput(0x13, report);
            }
            Start(block);
        }

        /// <summary>A report of the game's own making.</summary>
        public void Send(byte id, byte[] report) => _game.OnHidOutput(id, report);

        private void Start(byte block) => _game.OnHidOutput(0x1A, new byte[] { block, 1, 1 });
        public void End(byte block) => _game.OnHidOutput(0x1A, new byte[] { block, 3, 0 });

        public void Force(short magnitude, ushort direction = 8192, byte block = 1)
        {
            Effect(block, 0x01, direction);
            var level = BitConverter.GetBytes(magnitude);
            _game.OnHidOutput(0x15, new byte[] { block, level[0], level[1] });
            Start(block);
        }

        /// <summary>A waveform of 100 ms.</summary>
        public void Sine(short magnitude, ushort phase = 0, ushort direction = 8192, short offset = 0, uint period = 100)
            => Wave(0x04, magnitude, phase, direction, offset, period);

        public void Wave(byte type, short magnitude, ushort phase = 0, ushort direction = 8192, short offset = 0, uint period = 100, byte block = 1,
            byte gain = 255)
        {
            Effect(block, type, direction, gain);
            var report = new byte[11];
            report[0] = block;
            BitConverter.GetBytes(magnitude).CopyTo(report, 1);
            BitConverter.GetBytes(offset).CopyTo(report, 3);
            BitConverter.GetBytes(phase).CopyTo(report, 5);
            BitConverter.GetBytes(period).CopyTo(report, 7);
            _game.OnHidOutput(0x14, report);
            Start(block);
        }

        public void Spring(short coefficient) => Condition(8, coefficient);
        public void Damper(short coefficient) => Condition(9, coefficient);
        public void Inertia(short coefficient) => Condition(10, coefficient);
        public void Friction(short coefficient) => Condition(11, coefficient);
        public void EndForce() => End(1);
        public void EndCondition(byte type) => End((byte)(type - 6));
        public void EndSpring() => EndCondition(8);
        public void EndDamper() => EndCondition(9);
        public void EndFriction() => EndCondition(11);

        /// <summary>The game closes: the driver resets the controller's
        /// effects.</summary>
        public void Close() => _game.OnHidOutput(0x1C, new byte[] { 4 });
    }
}
