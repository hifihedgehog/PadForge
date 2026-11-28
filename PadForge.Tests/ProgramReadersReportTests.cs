using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services.Automation;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Automation sessions tell the engine's read gate how many program
    /// and plugin sessions are live, on a change only and once to each new
    /// engine. While one is live every device is read, as with no gate, and
    /// when the last ends the gate decides again.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class ProgramReadersReportTests
    {
        private static readonly Guid Named = new("e0000000-0000-4000-8000-00000000000e");
        private static readonly Guid Unnamed = new("f0000000-0000-4000-8000-00000000000f");

        /// <summary>An engine over two web pads standing in for keyboards, one
        /// on slot 0 and one nothing names, with the statics it touches saved
        /// and put back (ReadGateTests' rig).</summary>
        private sealed class Rig : IDisposable
        {
            private readonly DeviceCollection _devices = SettingsManager.UserDevices;
            private readonly SettingsCollection _settings = SettingsManager.UserSettings;
            private readonly bool[] _created = SettingsManager.SlotCreated;
            private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
            private readonly PadForge.Services.GlobalMacroData[] _globals = SettingsManager.GlobalMacros;
            private readonly Action<UserDevice[], int, InputManager.AutomationPassRun> _automation = InputManager.AutomationPass;
            private readonly Action _read;

            public readonly InputManager Im;
            public readonly Dictionary<Guid, (UserDevice Row, WebControllerDevice Pad)> Pads = new();

            public Rig(bool gateHeard)
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.GlobalMacros = null;
                InputManager.AutomationPass = null;
                InputManager.ReadPauseFamilyForTest = _ => 1;
                InputManager.MergedRowForTest = _ => false;
                Im = new InputManager { ReadGateScanInline = true, QuietCountForTest = null };
                if (gateHeard)
                {
                    Im.ReportWindowShown(false);
                    Im.ReportRemoteLinkShared(Array.Empty<Guid>());
                }
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Named, MapTo = 0 });
                foreach (var guid in new[] { Named, Unnamed })
                {
                    var pad = new WebControllerDevice(guid.ToString(), "Program reader probe") { HasRumble = false };
                    pad.SetConnected(true);
                    var row = new UserDevice
                    {
                        InstanceGuid = guid, Device = pad, IsOnline = true,
                        CapType = InputDeviceType.Keyboard, VendorId = 0x1234, ProdId = 0x5678,
                    };
                    SettingsManager.UserDevices.Items.Add(row);
                    Pads[guid] = (row, pad);
                }
                _read = (Action)Delegate.CreateDelegate(typeof(Action), Im,
                    typeof(InputManager).GetMethod("UpdateInputStates", BindingFlags.NonPublic | BindingFlags.Instance));
            }

            /// <summary>One pass after pass <paramref name="pass"/>'s inputs land.
            /// Returns each pad's read and state.</summary>
            public Dictionary<Guid, (bool Read, CustomInputState State)> Pass(int pass)
            {
                var before = new Dictionary<Guid, long>();
                int beat = 0;
                foreach (var (guid, (row, pad)) in Pads)
                {
                    before[guid] = row.InputStateSeq;
                    pad.UpdateButton(beat, (pass + beat) % 3 == 0);
                    pad.UpdateAxis(0, (pass * 997 + beat * 131) % 65536);
                    beat++;
                }
                _read();
                var seen = new Dictionary<Guid, (bool, CustomInputState)>();
                foreach (var (guid, (row, _)) in Pads)
                    seen[guid] = (row.InputStateSeq != before[guid], row.InputState?.Clone());
                return seen;
            }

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
                InputManager.AutomationPass = _automation;
                InputManager.ReadPauseFamilyForTest = null;
                InputManager.MergedRowForTest = null;
            }
        }

        private static AutomationHost NewHost(out string name)
        {
            name = Guid.NewGuid().ToString("N");
            return new AutomationHost(new RecordingAutomationTarget(), new InlineAutomationUi(), "PadForge.Tests.Control." + name,
                automationPipeName: "PadForge.Tests.Automation." + name);
        }

        private static AutomationSession NewSession(AutomationHost host, int number)
            => new AutomationSession(host.Sessions, new MemoryStream(), null, number, CancellationToken.None, () => 0);

        private static void Open(AutomationHost host, AutomationSession session)
            => Assert.True(host.Sessions.Open(session, out string refusal), refusal);

        /// <summary>Old against new. The old run is the gate before it heard
        /// any count, which reads every device. In the new run the gate heard
        /// the window and Remote Link. Passes 0 and 1 have no session, and the
        /// device nothing names pauses. A session opens before pass 2: both
        /// devices are read, with the old run's states. It ends before pass 6:
        /// the unnamed device pauses again, and the named one is read on.</summary>
        [Fact]
        public void ASessionReadsEveryDevice_AndItsEndLetsTheGateDecideAgain()
        {
            const int Passes = 8;
            var before = new List<Dictionary<Guid, (bool Read, CustomInputState State)>>();
            using (var old = new Rig(gateHeard: false))
                for (int pass = 0; pass < Passes; pass++) before.Add(old.Pass(pass));

            using var rig = new Rig(gateHeard: true);
            using var host = NewHost(out _);
            host.Sessions.ProgramReadersSink = rig.Im.ReportProgramReaders;
            host.Sessions.AttachEngine(new AutomationTestEngine(rig.Im));
            var session = NewSession(host, 1);
            for (int pass = 0; pass < Passes; pass++)
            {
                if (pass == 2) Open(host, session);
                if (pass == 6) host.Sessions.End(session);
                var now = rig.Pass(pass);

                Assert.True(before[pass][Named].Read && before[pass][Unnamed].Read, $"old run, pass {pass}");
                Assert.True(now[Named].Read, $"named, pass {pass}");
                Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(before[pass][Named].State, now[Named].State));
                bool live = pass >= 2 && pass < 6;
                if (live)
                {
                    Assert.True(now[Unnamed].Read, $"unnamed, pass {pass}, a session live");
                    Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(before[pass][Unnamed].State, now[Unnamed].State));
                }
                else
                {
                    Assert.False(now[Unnamed].Read, $"unnamed, pass {pass}, no session");
                    Assert.Null(now[Unnamed].State);
                }
            }
        }

        /// <summary>A rig whose unnamed pad is paused, with a host whose
        /// sessions report to its gate, and a session opened and allowed to
        /// read, whose answers land in <paramref name="lines"/>.</summary>
        private static (AutomationHost Host, AutomationSession Session) OpenOnAPause(Rig rig, List<string> lines)
        {
            var host = NewHost(out _);
            host.Apply(true, AutomationLevel.Read);
            host.Sessions.ProgramReadersSink = rig.Im.ReportProgramReaders;
            host.Sessions.PausedReadSource = rig.Im.PausedReadDone;
            host.Sessions.AttachEngine(new AutomationTestEngine(rig.Im));
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Null(rig.Pads[Unnamed].Row.InputState);
            Assert.Equal(1, rig.Im.ReadsPausedCount);
            var session = NewSession(host, 1);
            Open(host, session);
            session.Granted = AutomationLevel.Read;
            session.Outbox.Sink = line => { lock (lines) lines.Add(line); };
            return (host, session);
        }

        /// <summary>A program's first read of a device the gate paused
        /// before its session opened answers the device's state from the
        /// pass that resumes it, as with every device read, and never
        /// offline.</summary>
        [Fact]
        public async System.Threading.Tasks.Task AFirstReadOfAPausedDevice_AnswersItsStateFromTheNextPass()
        {
            using var rig = new Rig(gateHeard: true);
            var lines = new List<string>();
            var (host, session) = OpenOnAPause(rig, lines);
            using (host)
            {
                var row = rig.Pads[Unnamed].Row;
                var read = host.Sessions.RunAsync(session, AutomationLine.Parse("read " + AutomationDevices.IdOf(Unnamed)));
                Assert.False(read.IsCompleted, "the read answered before the device was read: " + string.Join(" / ", lines));
                var seen = rig.Pass(3);
                Assert.True(seen[Unnamed].Read);
                await read.WaitAsync(TimeSpan.FromSeconds(5));
                int buttons = Math.Max(row.CapButtonCount, row.CapButtonIndices is { Length: > 0 } b ? b[^1] + 1 : 0);
                lock (lines) Assert.Equal(new[] { AutomationDevices.StateLine(seen[Unnamed].State, buttons) }, lines);
            }
        }

        /// <summary>The caps of a device the gate paused are answered once the
        /// device is read, so its battery is known.</summary>
        [Fact]
        public async System.Threading.Tasks.Task TheCapsOfAPausedDevice_AreAnsweredOnceItIsRead()
        {
            using var rig = new Rig(gateHeard: true);
            var lines = new List<string>();
            var (host, session) = OpenOnAPause(rig, lines);
            using (host)
            {
                var caps = host.Sessions.RunAsync(session, AutomationLine.Parse("caps " + AutomationDevices.IdOf(Unnamed)));
                Assert.False(caps.IsCompleted);
                rig.Pass(3);
                await caps.WaitAsync(TimeSpan.FromSeconds(5));
                lock (lines) Assert.Equal("ok", lines[^1]);
            }
        }

        /// <summary>The focus suspension runs no Step 2: a session that opens
        /// in it has the paused devices read there, once, with their state
        /// now, and a reader waiting for one is let go.</summary>
        [Fact]
        public async System.Threading.Tasks.Task InAFocusSuspension_ASessionHasThePausedDevicesRead()
        {
            using var rig = new Rig(gateHeard: true);
            rig.Im.ReportProgramReaders(0);
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            var row = rig.Pads[Unnamed].Row;
            Assert.Null(row.InputState);
            // With no reader of every device, nothing is read.
            rig.Im.ResumeReadsWhileSuspended();
            Assert.Null(row.InputState);
            rig.Im.ReportProgramReaders(1);
            var waiting = AutomationDevices.UntilRead(row, rig.Im.PausedReadDone);
            Assert.False(waiting.IsCompleted);
            rig.Pads[Unnamed].Pad.UpdateButton(1, true);
            rig.Im.ResumeReadsWhileSuspended();
            await waiting.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(row.InputState);
            Assert.True(row.InputState.Buttons[1]);
            Assert.Equal(0, rig.Im.ReadsPausedCount);
        }

        /// <summary>In a focus suspension, which reads the devices only on a
        /// session's ask while nothing follows them, a program's read asks
        /// for one and answers the state read then.</summary>
        [Fact]
        public async System.Threading.Tasks.Task InAFocusSuspension_AProgramsReadAnswersTheStateReadOnItsAsk()
        {
            using var rig = new Rig(gateHeard: true);
            var lines = new List<string>();
            var (host, session) = OpenOnAPause(rig, lines);
            using (host)
            {
                rig.Pass(3);
                rig.Im.SuspendWhenBackground = true;
                rig.Im.HostIsForeground = false;
                Assert.True(rig.Im.BeginSuspendedPass(() => { }, () => { }));
                var (row, pad) = rig.Pads[Named];
                pad.UpdateButton(4, true);
                var read = host.Sessions.RunAsync(session, AutomationLine.Parse("read " + AutomationDevices.IdOf(Named)));
                Assert.False(read.IsCompleted, "the read answered before the device was read: " + string.Join(" / ", lines));
                rig.Im.RestSuspended(5, rig.Im.RunGenerationForTest, 0);
                await read.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(row.ReadInputState.Buttons[4]);
                int buttons = Math.Max(row.CapButtonCount, row.CapButtonIndices is { Length: > 0 } b ? b[^1] + 1 : 0);
                lock (lines) Assert.Equal(new[] { AutomationDevices.StateLine(row.ReadInputState, buttons) }, lines);
            }
        }

        /// <summary>A read of a device with no state that the gate did not
        /// pause answers at once, as before.</summary>
        [Fact]
        public void ADeviceWithNoStateTheGateDidNotPause_IsNotWaitedFor()
        {
            using var rig = new Rig(gateHeard: false);
            var row = rig.Pads[Unnamed].Row;
            Assert.Null(row.InputState);
            Assert.True(AutomationDevices.UntilRead(row, rig.Im.PausedReadDone).IsCompleted);
        }

        /// <summary>The gate hears a count when it changes, never a repeat,
        /// and a new engine hears the count once whether or not it
        /// changed.</summary>
        [Fact]
        public void TheGateHearsTheCountOnAChange_AndANewEngineHearsItOnce()
        {
            var heard = new List<int>();
            using var host = NewHost(out _);
            host.Sessions.ProgramReadersSink = live => { lock (heard) heard.Add(live); };
            var first = NewSession(host, 1);
            var second = NewSession(host, 2);
            Open(host, first);
            Open(host, second);
            host.Sessions.End(first);
            host.Sessions.End(first);
            host.Sessions.End(second);
            Assert.Equal(new[] { 1, 2, 1, 0 }, heard);
            host.Sessions.AttachEngine(new AutomationTestEngine(new InputManager()));
            Assert.Equal(new[] { 1, 2, 1, 0, 0 }, heard);
        }
    }
}
