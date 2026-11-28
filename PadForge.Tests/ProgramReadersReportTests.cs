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
