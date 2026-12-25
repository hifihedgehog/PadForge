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

            /// <summary>Whether the wheel takes the report with this number,
            /// counted from the start.</summary>
            public Func<int, bool> Takes = _ => true;

            public Rig(int vendor, int product)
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
                setting.SetPadSetting(new PadSetting { RotationRange = "540", AutoCenterStrength = "0", WheelRpmLeds = "0" });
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
                WheelCenteringWriter.ResetDevice(_wheel.DevicePath);
                LogitechRawHidWriter.ResetDevice(_wheel.DevicePath);
                ThrustmasterRawHidWriter.ResetDevice(_wheel.DevicePath);
            }

            private List<string> Sent(Action act)
            {
                _sent.Clear();
                using (RawHidOutput.CaptureForTest((_, report) =>
                       {
                           if (!Takes(_asked++)) return false;
                           _sent.Add(Convert.ToHexString(report));
                           return true;
                       }))
                    act();
                return new List<string>(_sent);
            }

            /// <summary>What one pass of the poll thread sends the
            /// wheel.</summary>
            public List<string> Pass() => Sent(() =>
            {
                Play(_manager.VibrationStates[0]);
                typeof(InputManager).GetMethod("ApplyForceFeedback", Private)!.Invoke(_manager, new object[] { _wheel });
            });

            public List<string> StopEngine()
                => Sent(() => typeof(InputManager).GetMethod("StopNativeWheels", Private)!.Invoke(_manager, null));

            /// <summary>Takes the wheel off its controller.</summary>
            public void Unassign() => SettingsManager.UserSettings = new SettingsCollection();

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

        private Rig Wheel(int vendor, int product)
        {
            var rig = new Rig(vendor, product);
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
        /// side.</summary>
        private void Effect(byte block, byte type, ushort direction = 8192)
        {
            var report = new byte[21];
            report[0] = block;
            report[1] = type;
            report[2] = report[3] = 0xFF;
            report[10] = 255;
            BitConverter.GetBytes(direction).CopyTo(report, 13);
            _game.OnHidOutput(0x11, report);
        }

        /// <summary>A spring (8), a damper (9), an inertia (10) or a friction
        /// (11), in the block of its kind.</summary>
        public void Condition(byte type, short coefficient, int axes = 1)
        {
            byte block = (byte)(type - 6);
            Effect(block, type);
            for (int axis = 0; axis < axes; axis++)
            {
                var report = new byte[14];
                report[0] = block;
                report[1] = (byte)(axis << 4);
                BitConverter.GetBytes(coefficient).CopyTo(report, 4);
                BitConverter.GetBytes(coefficient).CopyTo(report, 6);
                BitConverter.GetBytes((ushort)10000).CopyTo(report, 8);
                BitConverter.GetBytes((ushort)10000).CopyTo(report, 10);
                _game.OnHidOutput(0x13, report);
            }
            Start(block);
        }

        private void Start(byte block) => _game.OnHidOutput(0x1A, new byte[] { block, 1, 1 });
        private void End(byte block) => _game.OnHidOutput(0x1A, new byte[] { block, 3, 0 });

        public void Force(short magnitude)
        {
            Effect(1, 0x01);
            var level = BitConverter.GetBytes(magnitude);
            _game.OnHidOutput(0x15, new byte[] { 1, level[0], level[1] });
            Start(1);
        }

        /// <summary>A waveform of 100 ms.</summary>
        public void Sine(short magnitude, ushort phase = 0, ushort direction = 8192, short offset = 0)
        {
            Effect(1, 0x04, direction);
            var report = new byte[11];
            report[0] = 1;
            BitConverter.GetBytes(magnitude).CopyTo(report, 1);
            BitConverter.GetBytes(offset).CopyTo(report, 3);
            BitConverter.GetBytes(phase).CopyTo(report, 5);
            BitConverter.GetBytes(100u).CopyTo(report, 7);
            _game.OnHidOutput(0x14, report);
            Start(1);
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
