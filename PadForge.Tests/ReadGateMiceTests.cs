using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.Touchpads;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The read pause for the kinds whose read drains what it hands out: a
    /// mouse and a touchpad read as a mouse. Their reads resume with nothing
    /// from the pause, as a device just opened. Mice that share a handle
    /// pause and resume together. The precision touchpad reader listens in
    /// the background only while a touchpad is read.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class ReadGateMiceTests
    {
        private static readonly Guid T = new("e0000000-0000-4000-8000-00000000000e");
        private static readonly Guid A = new("a1000000-0000-4000-8000-00000000000a");
        private static readonly Guid B = new("b1000000-0000-4000-8000-00000000000b");

        /// <summary>A touchpad read as a mouse with its counts and clock in
        /// the test's hands: each pass's counts wait until the next read takes
        /// them, as the reader's capture keeps them.</summary>
        private sealed class Pointer
        {
            public int Dx, Dy, Wheel;
            public long Now;

            public TouchpadMouseDevice Device(Guid row) => new(@"\\?\HID#TOUCHPAD", @"\\?\HID#MOUSE", row, "Probe touchpad",
                0x27C6, 0x01E0, null,
                consume: () =>
                {
                    var taken = (true, Dx, Dy, Wheel, 0);
                    Dx = Dy = Wheel = 0;
                    return taken;
                },
                timestamp: () => Now);
        }

        private sealed class Engine : IDisposable
        {
            private readonly DeviceCollection _devices = SettingsManager.UserDevices;
            private readonly SettingsCollection _settings = SettingsManager.UserSettings;
            private readonly bool[] _created = SettingsManager.SlotCreated;
            private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
            private readonly PadForge.Services.GlobalMacroData[] _globals = SettingsManager.GlobalMacros;
            private readonly Action _read;
            public readonly InputManager Im;

            public Engine(bool reported)
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.GlobalMacros = null;
                Im = new InputManager { ReadGateScanInline = true, QuietCountForTest = null };
                if (reported)
                {
                    Im.ReportWindowShown(false);
                    Im.ReportRemoteLinkShared(Array.Empty<Guid>());
                    Im.ReportProgramReaders(0);
                }
                _read = (Action)Delegate.CreateDelegate(typeof(Action), Im,
                    typeof(InputManager).GetMethod("UpdateInputStates", BindingFlags.NonPublic | BindingFlags.Instance));
            }

            public UserDevice Add(Guid guid, ISdlInputDevice device, bool online = true)
            {
                var row = new UserDevice { InstanceGuid = guid, Device = device, IsOnline = online, CapType = InputDeviceType.Mouse };
                SettingsManager.UserDevices.Items.Add(row);
                return row;
            }

            public void Read() => _read();

            public void Dispose()
            {
                // The plan the writers are held against is static: no other
                // test inherits it.
                InputManager.ForgetPlanNames();
                SettingsManager.UserDevices = _devices;
                SettingsManager.UserSettings = _settings;
                SettingsManager.SlotCreated = _created;
                SettingsManager.SlotMappingSets = _sets;
                SettingsManager.GlobalMacros = _globals;
                InputManager.ReadPauseFamilyForTest = null;
                InputManager.MergedRowForTest = null;
                InputManager.ReadGroupForTest = null;
                // The listener's ask is static: no other test inherits it.
                RawInputListener.SetMouseListening(true);
            }
        }

        /// <summary>The window shows on pass 3. The touchpad's counts of the
        /// paused passes are dropped, those of pass 3 reach pass 3's read, and
        /// from then on its states are a touchpad's that opened on pass 3 with
        /// nothing waiting: no stale pile, no lost first input.</summary>
        [Fact]
        public void ATouchpadMouseResumes_AsOneJustOpened_WithNothingFromThePause()
        {
            const int passes = 9, resume = 3;
            var resumed = new List<CustomInputState>();
            using (var engine = new Engine(reported: true))
            {
                var pointer = new Pointer();
                var row = engine.Add(T, pointer.Device(T));
                for (int pass = 0; pass < passes; pass++)
                {
                    if (pass == resume) engine.Im.ReportWindowShown(true);
                    pointer.Now = pass * 10_000;
                    pointer.Dx += 10 + pass; pointer.Dy -= pass; pointer.Wheel += pass % 2 == 0 ? 120 : 0;
                    engine.Read();
                    if (pass < resume) Assert.Null(row.InputState);
                    else resumed.Add(row.InputState.Clone());
                }
            }
            var opened = new List<CustomInputState>();
            using (var engine = new Engine(reported: false))
            {
                var pointer = new Pointer();
                UserDevice row = null;
                for (int pass = 0; pass < passes; pass++)
                {
                    pointer.Now = pass * 10_000;
                    if (pass == resume) row = engine.Add(T, pointer.Device(T));
                    // What the pause dropped never reaches the one just opened.
                    if (pass >= resume) { pointer.Dx += 10 + pass; pointer.Dy -= pass; pointer.Wheel += pass % 2 == 0 ? 120 : 0; }
                    engine.Read();
                    if (pass >= resume) opened.Add(row.InputState.Clone());
                }
            }
            Assert.Equal(opened.Count, resumed.Count);
            for (int i = 0; i < opened.Count; i++)
                Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(opened[i], resumed[i]));
            Assert.Equal(10 + resume, resumed[0].MouseRawDX);
        }

        [Fact]
        public void MiceOfOneReadGroup_ReadTogether_WhenOneIsNamed()
        {
            using var engine = new Engine(reported: true);
            InputManager.ReadPauseFamilyForTest = _ => 5;
            InputManager.ReadGroupForTest = _ => "handle 0";
            var a = engine.Add(A, new WebControllerDevice(A.ToString(), "a") { HasRumble = false });
            var b = engine.Add(B, new WebControllerDevice(B.ToString(), "b") { HasRumble = false });
            ((WebControllerDevice)a.Device).SetConnected(true);
            ((WebControllerDevice)b.Device).SetConnected(true);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            long seqB = b.InputStateSeq;
            engine.Read();
            engine.Read();
            Assert.Equal(seqB + 2, b.InputStateSeq);
            Assert.Equal(0, engine.Im.ReadsPausedCount);

            // Out of the group, the unnamed one pauses.
            InputManager.ReadGroupForTest = ud => ud.InstanceGuid;
            engine.Im.ReportProgramReaders(0);
            engine.Read();
            long after = b.InputStateSeq;
            engine.Read();
            Assert.Equal(after, b.InputStateSeq);
            Assert.Equal(1, engine.Im.ReadsPausedCount);
        }

        [Fact]
        public void TheTouchpadReaderListens_OnlyWhileATouchpadIsRead()
        {
            using var engine = new Engine(reported: true);
            InputManager.ReadPauseFamilyForTest = _ => 3;
            InputManager.MergedRowForTest = _ => false;
            var pad = engine.Add(A, new WebControllerDevice(A.ToString(), "a") { HasRumble = false });
            ((WebControllerDevice)pad.Device).SetConnected(true);
            engine.Read();
            Assert.False(engine.Im.TouchpadsListenForTest);

            // Named, it is read and the reader listens.
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            engine.Read();
            Assert.True(engine.Im.TouchpadsListenForTest);

            // The window shown reads everything, the touchpads with it.
            SettingsManager.UserSettings.Items.Clear();
            engine.Read();
            Assert.False(engine.Im.TouchpadsListenForTest);
            engine.Im.ReportWindowShown(true);
            engine.Read();
            Assert.True(engine.Im.TouchpadsListenForTest);
        }

        [Fact]
        public void TheRawInputListenerTakesTheMice_OnlyWhileAMouseIsRead()
        {
            using var engine = new Engine(reported: true);
            InputManager.ReadPauseFamilyForTest = _ => 5;
            InputManager.MergedRowForTest = _ => false;
            var mouse = engine.Add(A, new WebControllerDevice(A.ToString(), "a") { HasRumble = false });
            ((WebControllerDevice)mouse.Device).SetConnected(true);
            engine.Read();
            Assert.False(engine.Im.MiceListenForTest);
            Assert.False(RawInputListener.MouseListening);

            // Named, it is read and the listener takes the mice.
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            engine.Read();
            Assert.True(engine.Im.MiceListenForTest);
            Assert.True(RawInputListener.MouseListening);

            // A program or plugin session reads every device, the mice with it.
            SettingsManager.UserSettings.Items.Clear();
            engine.Read();
            Assert.False(engine.Im.MiceListenForTest);
            engine.Im.ReportProgramReaders(1);
            engine.Read();
            Assert.True(engine.Im.MiceListenForTest);

            // So does the window shown.
            engine.Im.ReportProgramReaders(0);
            engine.Read();
            Assert.False(engine.Im.MiceListenForTest);
            engine.Im.ReportWindowShown(true);
            engine.Read();
            Assert.True(engine.Im.MiceListenForTest);
            Assert.True(RawInputListener.MouseListening);
        }

        [Fact]
        public void APausedTouchpad_LeavesTheMiceListenedTo_WhileAMouseIsRead()
        {
            using var engine = new Engine(reported: true);
            InputManager.ReadPauseFamilyForTest = ud => ud.InstanceGuid == A ? 5 : 3;
            InputManager.MergedRowForTest = _ => false;
            var mouse = engine.Add(A, new WebControllerDevice(A.ToString(), "a") { HasRumble = false });
            var pad = engine.Add(B, new WebControllerDevice(B.ToString(), "b") { HasRumble = false });
            ((WebControllerDevice)mouse.Device).SetConnected(true);
            ((WebControllerDevice)pad.Device).SetConnected(true);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            engine.Read();
            Assert.Equal(1, engine.Im.ReadsPausedCount);
            Assert.True(engine.Im.MiceListenForTest);
            Assert.False(engine.Im.TouchpadsListenForTest);
        }

        [Fact]
        public void ANamedTouchpadThatIsOffline_KeepsTheReaderListening()
        {
            using var engine = new Engine(reported: true);
            InputManager.ReadPauseFamilyForTest = _ => 3;
            InputManager.MergedRowForTest = _ => false;
            var pad = engine.Add(A, new WebControllerDevice(A.ToString(), "a") { HasRumble = false });
            ((WebControllerDevice)pad.Device).SetConnected(true);
            engine.Read();
            Assert.False(engine.Im.TouchpadsListenForTest);

            // A touchpad the slots name comes back only through a report the
            // reader takes while it listens.
            var offline = engine.Add(B, null, online: false);
            offline.CapType = InputDeviceType.Touchpad;
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = B, MapTo = 0 });
            engine.Read();
            Assert.True(engine.Im.TouchpadsListenForTest);
            Assert.Equal(1, engine.Im.ReadsPausedCount);
        }

        private const ushort RiMouseWheel = 0x0400;

        /// <summary>A mouse wrapper's drain drops the listener's counts and
        /// wheel units for its handle and its velocity window: the read after
        /// it, and every read after that, equal a mouse's just opened that
        /// was handed the same records.</summary>
        [Fact]
        public void AMouseDrain_DropsThePile_AndReadsAsAMouseJustOpened()
        {
            var drained = new IntPtr(0x0A0D2001);
            var fresh = new IntPtr(0x0A0D2002);
            try
            {
                var paused = new SdlMouseWrapper();
                paused.Open(new RawInputListener.DeviceInfo { Handle = drained, Name = "paused", DevicePath = @"\\?\HID#PAUSED" });
                paused.GetCurrentState();
                RawInputListener.ApplyMouseRecord(drained, 0, RiMouseWheel, 120, 40, -30, 0);
                paused.DiscardPendingMotion();

                var opened = new SdlMouseWrapper();
                opened.Open(new RawInputListener.DeviceInfo { Handle = fresh, Name = "opened", DevicePath = @"\\?\HID#OPENED" });

                for (int step = 0; step < 4; step++)
                {
                    if (step > 0)
                    {
                        RawInputListener.ApplyMouseRecord(drained, 0, 0, 0, 3 * step, -step, 0);
                        RawInputListener.ApplyMouseRecord(fresh, 0, 0, 0, 3 * step, -step, 0);
                    }
                    var a = paused.GetCurrentState();
                    var b = opened.GetCurrentState();
                    Assert.Equal((b.MouseRawDX, b.MouseRawDY, b.MouseRawWheel, b.MouseRawWheelH),
                        (a.MouseRawDX, a.MouseRawDY, a.MouseRawWheel, a.MouseRawWheelH));
                    if (step == 0) Assert.Equal((0, 0, 0), (a.MouseRawDX, a.MouseRawDY, a.MouseRawWheel));
                }
            }
            finally
            {
                RawInputListener.ConsumeMouseDelta(RawInputListener.AggregateMouseHandle, out _, out _);
                RawInputListener.ConsumeMouseScroll(RawInputListener.AggregateMouseHandle);
            }
        }
    }
}
