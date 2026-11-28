using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The reads that pause while nothing reads the device: for every kind of
    /// consumer, the device it names is read on every pass and gives the
    /// same states as with no pause at all, and a device nothing names is not
    /// read and publishes no state. While a reader has not reported, while
    /// the window is shown, while a program session is live, while a program
    /// follows devices and while a global macro exists, every device is read.
    /// A device whose reads resume starts as a device that just came online.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class ReadGateTests
    {
        private static readonly Guid A = new("a0000000-0000-4000-8000-00000000000a");
        private static readonly Guid B = new("b0000000-0000-4000-8000-00000000000b");
        private static readonly Guid C = new("c0000000-0000-4000-8000-00000000000c");
        private static readonly Guid M = new("d0000000-0000-4000-8000-00000000000d");

        /// <summary>An engine over web pads standing in for keyboards
        /// (family 1), with the statics it touches saved and put back.</summary>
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

            public Rig(bool reported, params Guid[] guids)
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.GlobalMacros = null;
                InputManager.AutomationPass = null;
                InputManager.ReadPauseFamilyForTest = ud => ud.InstanceGuid == C ? 0 : 1;
                InputManager.MergedRowForTest = ud => ud.InstanceGuid == M;
                Im = new InputManager { ReadGateScanInline = true, QuietCountForTest = null };
                if (reported)
                {
                    Im.ReportWindowShown(false);
                    Im.ReportRemoteLinkShared(Array.Empty<Guid>());
                    Im.ReportProgramReaders(0);
                }
                foreach (var guid in guids)
                {
                    // A keyboard has nothing to rumble.
                    var pad = new WebControllerDevice(guid.ToString(), "Gate probe") { HasRumble = false };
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

            public MappingSet Set(int slot) => SettingsManager.SlotMappingSets[slot] ??= new MappingSet();

            /// <summary>One pass, after the inputs of pass <paramref name="pass"/>
            /// land: each pad's button moves on its own beat.</summary>
            public void Pass(int pass)
            {
                int beat = 0;
                foreach (var (_, pad) in Pads.Values)
                {
                    pad.UpdateButton(beat, (pass + beat) % 3 == 0);
                    pad.UpdateAxis(0, (pass * 997 + beat * 131) % 65536);
                    beat++;
                }
                _read();
            }

            /// <summary>Step 2 alone, with no input moved.</summary>
            public void ReadOnly() => _read();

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

        private readonly record struct Seen(bool Read, CustomInputState State);

        /// <summary>Each device's reads and states over <paramref name="passes"/>
        /// passes, with <paramref name="consume"/> applied before the first.</summary>
        private static Dictionary<Guid, List<Seen>> Run(bool reported, Action<Rig> consume, int passes, params Guid[] guids)
        {
            using var rig = new Rig(reported, guids);
            consume?.Invoke(rig);
            var seen = new Dictionary<Guid, List<Seen>>();
            foreach (var guid in guids) seen[guid] = new List<Seen>();
            var seq = new Dictionary<Guid, long>();
            foreach (var guid in guids) seq[guid] = rig.Pads[guid].Row.InputStateSeq;
            for (int pass = 0; pass < passes; pass++)
            {
                rig.Pass(pass);
                foreach (var guid in guids)
                {
                    var row = rig.Pads[guid].Row;
                    seen[guid].Add(new Seen(row.InputStateSeq != seq[guid], row.InputState?.Clone()));
                    seq[guid] = row.InputStateSeq;
                }
            }
            return seen;
        }

        private static void ReadAsBefore(List<Seen> before, List<Seen> now, string what)
        {
            Assert.Equal(before.Count, now.Count);
            for (int pass = 0; pass < now.Count; pass++)
            {
                Assert.True(now[pass].Read, $"{what}: not read on pass {pass}");
                Assert.True(before[pass].Read, $"{what}: the reference run did not read pass {pass}");
                Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(before[pass].State, now[pass].State));
            }
        }

        private static void NeverRead(List<Seen> now, string what)
        {
            for (int pass = 0; pass < now.Count; pass++)
            {
                Assert.False(now[pass].Read, $"{what}: read on pass {pass}");
                Assert.Null(now[pass].State);
            }
        }

        public static IEnumerable<object[]> Consumers() => new[]
        {
            new object[] { "slot" }, new object[] { "row source" }, new object[] { "row descriptor" },
            new object[] { "row key" }, new object[] { "activator" }, new object[] { "menu" },
            new object[] { "pad setting" }, new object[] { "macro trigger" }, new object[] { "macro action" },
            new object[] { "remote link" }, new object[] { "idle disconnect" }, new object[] { "haptic mirror" },
        };

        private static void Consume(string kind, Rig rig)
        {
            string a = A.ToString();
            switch (kind)
            {
                case "slot":
                    SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
                    break;
                case "row source":
                    rig.Set(1).Rows.Add(new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = a } } });
                    break;
                case "row descriptor":
                    rig.Set(1).Rows.Add(new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DescriptorDeviceGuid = a } } });
                    break;
                case "row key":
                    rig.Set(1).Rows.Add(new MappingRow { Target = "ButtonA", Sources = { new MappingSource { ParamUpDeviceGuid = a } } });
                    break;
                case "activator":
                    rig.Set(2).ShiftActivators.Add(new ShiftActivator { DeviceGuid = a });
                    break;
                case "menu":
                    rig.Set(3).Menus.Add(new MenuDefinitionEntry { DeviceGuid = a });
                    break;
                case "pad setting":
                    var us = new UserSetting { InstanceGuid = C, MapTo = 0 };
                    us.SetPadSetting(new PadSetting { GyroAimEngageDeviceGuid = a });
                    SettingsManager.UserSettings.Items.Add(us);
                    break;
                case "macro trigger":
                    rig.Im.MacroSnapshots[0] = new[] { new MacroItem { TriggerDeviceGuid = A } };
                    break;
                case "macro action":
                    var macro = new MacroItem();
                    macro.Actions.Add(new MacroAction { SourceDeviceGuid = A });
                    rig.Im.MacroSnapshots[4] = new[] { macro };
                    break;
                case "remote link":
                    rig.Im.ReportRemoteLinkShared(new[] { A });
                    break;
                case "idle disconnect":
                    rig.Pads[A].Row.IdleDisconnectSeconds = 300;
                    break;
                case "haptic mirror":
                    // Slot 0's mirror engages while a button of A is held,
                    // set in the window and handed over by the provider.
                    SettingsManager.SlotCreated[0] = true;
                    rig.Im.HapticMirrorEngageConfigProvider = slot => slot == 0
                        ? new List<(Guid, int, string, string, int)> { (C, 1, a, "Button 0", 0) }
                        : null;
                    typeof(InputManager).GetMethod("UpdateHapticMirrorEngageStates", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(rig.Im, null);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }
        }

        [Theory]
        [MemberData(nameof(Consumers))]
        public void ADeviceAConsumerNames_ReadsAsWithNoPause_AndTheOtherPauses(string kind)
        {
            var before = Run(reported: false, rig => Consume(kind, rig), 8, A, B);
            var now = Run(reported: true, rig => Consume(kind, rig), 8, A, B);
            ReadAsBefore(before[A], now[A], kind);
            NeverRead(now[B], kind + ", unnamed device");
        }

        [Fact]
        public void ADeviceOfAKindThatMayNotPause_IsAlwaysRead()
        {
            var before = Run(reported: false, null, 6, B, C);
            var now = Run(reported: true, null, 6, B, C);
            ReadAsBefore(before[C], now[C], "a kind that may not pause");
            NeverRead(now[B], "unnamed device");
        }

        [Fact]
        public void AMergedRowNamedAnywhere_KeepsItsWholeFamilyRead()
        {
            Action<Rig> consume = _ => SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = M, MapTo = 0 });
            var before = Run(reported: false, consume, 6, A, B, M);
            var now = Run(reported: true, consume, 6, A, B, M);
            ReadAsBefore(before[A], now[A], "family member A");
            ReadAsBefore(before[B], now[B], "family member B");
            ReadAsBefore(before[M], now[M], "merged row");
        }

        [Fact]
        public void AnUnnamedMemberIsPaused_WhileOnlyAnotherMemberIsNamed()
        {
            Action<Rig> consume = _ => SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            var now = Run(reported: true, consume, 6, A, B, M);
            NeverRead(now[B], "unnamed member");
            NeverRead(now[M], "unnamed merged row");
        }

        public static IEnumerable<object[]> EveryRead() => new[]
        {
            new object[] { "unreported" }, new object[] { "window shown" }, new object[] { "program session" },
            new object[] { "program follows" }, new object[] { "global macro" },
        };

        [Theory]
        [MemberData(nameof(EveryRead))]
        public void WhileAReaderOfEveryDeviceIsThere_EveryDeviceIsRead(string why)
        {
            bool reported = why != "unreported";
            Action<Rig> consume = rig =>
            {
                switch (why)
                {
                    case "window shown": rig.Im.ReportWindowShown(true); break;
                    case "program session": rig.Im.ReportProgramReaders(1); break;
                    case "program follows": InputManager.AutomationPass = (_, _, _) => { }; break;
                    case "global macro": SettingsManager.GlobalMacros = new[] { new PadForge.Services.GlobalMacroData() }; break;
                }
            };
            var before = Run(reported: false, null, 6, A, B);
            var now = Run(reported, consume, 6, A, B);
            ReadAsBefore(before[A], now[A], why);
            ReadAsBefore(before[B], now[B], why);
        }

        /// <summary>A plugin's input pick listens to every device, and goes
        /// on with the window in the tray: while it listens every device is
        /// read, and its end lets the gate pause again.</summary>
        [Fact]
        public void WhileAPluginsInputPickListens_EveryDeviceIsRead()
        {
            var source = PadForge.Services.Plugins.PluginInputPick.Source;
            try
            {
                using var rig = new Rig(reported: true, A);
                var row = rig.Pads[A].Row;
                for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
                Assert.Null(row.InputState);
                PadForge.Services.Plugins.PluginInputPick.Source = () => new List<(Guid, CustomInputState)> { (A, new CustomInputState()) };
                PadForge.Services.Plugins.PluginInputPick.Start(null, (_, _) => { });
                Assert.True(PadForge.Services.Plugins.PluginInputPick.Listening);
                long seq = row.InputStateSeq;
                rig.Pass(3);
                Assert.NotEqual(seq, row.InputStateSeq);
                Assert.NotNull(row.InputState);
                // A new pick with nothing to listen to ends the one before.
                PadForge.Services.Plugins.PluginInputPick.Source = () => new List<(Guid, CustomInputState)>();
                PadForge.Services.Plugins.PluginInputPick.Start(null, (_, _) => { });
                Assert.False(PadForge.Services.Plugins.PluginInputPick.Listening);
                rig.Pass(4);
                rig.Pass(5);
                Assert.Null(row.InputState);
            }
            finally { PadForge.Services.Plugins.PluginInputPick.Source = source; }
        }

        /// <summary>With the window hidden, a writer that rewrites a row's
        /// sources in place (the push of the window's last edits, which lands
        /// after the hide) and names a paused device has it read: from the
        /// next pass when it lands between two, and in that pass at the late
        /// check when it lands after Step 2. A write that names only devices
        /// the plan was decided from moves nothing, and while every device is
        /// read the writers cost nothing.</summary>
        [Fact]
        public void AnInPlaceWriteWithTheWindowHidden_ThatNamesAPausedDevice_HasItRead()
        {
            using var rig = new Rig(reported: true, A, B);
            var row = new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = B.ToString() } } };
            rig.Set(1).Rows.Add(row);
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            var a = rig.Pads[A].Row;
            Assert.Null(a.InputState);
            Assert.Equal(1, rig.Im.ReadsPausedCount);

            int moved = InputManager.NamesWrittenForTest;
            row.Sources = new List<MappingSource> { new() { DeviceGuid = B.ToString() } };
            InputManager.NamesWritten();
            Assert.Equal(moved, InputManager.NamesWrittenForTest);
            rig.Pass(3);
            Assert.Null(a.InputState);

            // Between two passes: the next pass's key reads A.
            row.Sources = new List<MappingSource> { new() { DeviceGuid = A.ToString() } };
            InputManager.NamesWritten();
            for (int pass = 4; pass < 7; pass++)
            {
                long seq = a.InputStateSeq;
                rig.Pass(pass);
                Assert.NotEqual(seq, a.InputStateSeq);
            }
            var b = rig.Pads[B].Row;
            Assert.Null(b.InputState);

            // After Step 2: the late check reads B in that pass.
            rig.ReadOnly();
            row.Sources = new List<MappingSource> { new() { DeviceGuid = A.ToString() }, new() { DeviceGuid = B.ToString() } };
            InputManager.NamesWritten();
            Call(rig.Im, "CheckReadGateLate");
            Assert.NotNull(b.InputState);

            // The window shown: no walk, no move.
            rig.Im.ReportWindowShown(true);
            rig.Pass(7);
            int walks = InputManager.NamesWalksForTest;
            moved = InputManager.NamesWrittenForTest;
            row.Sources = new List<MappingSource>();
            InputManager.NamesWritten();
            Assert.Equal(walks, InputManager.NamesWalksForTest);
            Assert.Equal(moved, InputManager.NamesWrittenForTest);
        }

        /// <summary>A write that lands while a scan is owed, before its plan
        /// is taken, keeps that plan from being taken: the scan may have read
        /// the configuration before the write.</summary>
        [Fact]
        public async System.Threading.Tasks.Task AWriteWhileAScanIsOwed_KeepsItsPlanFromBeingTaken()
        {
            using var rig = new Rig(reported: true, A, B);
            rig.Im.ReadGateScanInline = false;
            var scanField = typeof(InputManager).GetField("_gateScan", BindingFlags.NonPublic | BindingFlags.Instance);
            async System.Threading.Tasks.Task Pass(int pass)
            {
                rig.Pass(pass);
                if (scanField.GetValue(rig.Im) is System.Threading.Tasks.Task scan) await scan;
            }
            var row = new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = B.ToString() } } };
            rig.Set(1).Rows.Add(row);
            // The window shown: every device is read, and no plan holds the
            // writers.
            rig.Im.ReportWindowShown(true);
            for (int pass = 0; pass < 3; pass++) await Pass(pass);
            var a = rig.Pads[A].Row;
            Assert.NotNull(a.InputState);

            // The hide owes a scan, which reads the row naming B.
            rig.Im.ReportWindowShown(false);
            await Pass(3);
            // The write names A before the scan's plan is taken.
            row.Sources = new List<MappingSource> { new() { DeviceGuid = A.ToString() } };
            InputManager.NamesWritten();
            for (int pass = 4; pass < 8; pass++)
            {
                long seq = a.InputStateSeq;
                await Pass(pass);
                Assert.NotEqual(seq, a.InputStateSeq);
            }
        }

        /// <summary>The window's in-place writers ask the gate after they
        /// write: the grid push, the pad settings push, a device's settings
        /// save, and the merge of the pad settings' legacy fields into the
        /// rows.</summary>
        [Fact]
        public void TheInPlaceWriters_AskTheGateAfterTheyWrite()
        {
            using var rig = new Rig(reported: true, A);
            SettingsManager.SlotCreated[0] = true;
            var vm = new MainViewModel();
            var ss = new PadForge.Services.SettingsService(vm);

            int asked = InputManager.NamesChecksForTest;
            ss.PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(asked + 1, InputManager.NamesChecksForTest);

            // The pad settings push runs the grid push inside it too.
            asked = InputManager.NamesChecksForTest;
            ss.UpdatePadSettingsFromViewModels();
            Assert.Equal(asked + 2, InputManager.NamesChecksForTest);

            var us = new UserSetting { InstanceGuid = A, MapTo = 0 };
            us.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(us);
            var input = new PadForge.Services.InputService(vm);
            asked = InputManager.NamesChecksForTest;
            typeof(PadForge.Services.InputService).GetMethod("SaveViewModelToPadSetting", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(input, new object[] { vm.Pads[0], A, false });
            Assert.Equal(asked + 1, InputManager.NamesChecksForTest);

            asked = InputManager.NamesChecksForTest;
            PadForge.Services.SettingsService.RefreshMappingSetsFromLegacy();
            Assert.Equal(asked + 1, InputManager.NamesChecksForTest);
        }

        /// <summary>With the window hidden, an autosave tick (the pad settings
        /// push and the grid push, which move the configuration generation on
        /// every call) that names no device the plan pauses leaves the pause
        /// in place: the next pass does not read the paused device and keeps
        /// the plan, and the late check after Step 2 does not read it
        /// either.</summary>
        [Fact]
        public async System.Threading.Tasks.Task AHiddenAutosaveTick_ThatNamesNoPausedDevice_LeavesThePause()
        {
            using var rig = new Rig(reported: true, A, B);
            rig.Im.ReadGateScanInline = false;
            var scanField = typeof(InputManager).GetField("_gateScan", BindingFlags.NonPublic | BindingFlags.Instance);
            var epochField = typeof(InputManager).GetField("_gateEpoch", BindingFlags.NonPublic | BindingFlags.Instance);
            async System.Threading.Tasks.Task Pass(int pass)
            {
                rig.Pass(pass);
                if (scanField.GetValue(rig.Im) is System.Threading.Tasks.Task scan) await scan;
            }
            rig.Set(1).Rows.Add(new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = B.ToString() } } });
            SettingsManager.SlotCreated[0] = true;
            var ss = new PadForge.Services.SettingsService(new MainViewModel());
            void Tick()
            {
                ss.UpdatePadSettingsFromViewModels();
                ss.PushUiExtraSourcesIntoSlotMappingSets();
            }
            for (int pass = 0; pass < 4; pass++) await Pass(pass);
            var a = rig.Pads[A].Row;
            Assert.Equal(1, rig.Im.ReadsPausedCount);
            Assert.Null(a.InputState);
            int epoch = (int)epochField.GetValue(rig.Im);

            // Between two passes.
            Tick();
            long seq = a.InputStateSeq;
            await Pass(4);
            Assert.Equal(seq, a.InputStateSeq);
            Assert.Equal(epoch, (int)epochField.GetValue(rig.Im));
            Assert.Equal(1, rig.Im.ReadsPausedCount);

            // After Step 2.
            rig.ReadOnly();
            Tick();
            seq = a.InputStateSeq;
            Call(rig.Im, "CheckReadGateLate");
            Assert.Equal(seq, a.InputStateSeq);
            Assert.Null(a.InputState);
            Assert.Equal(1, rig.Im.ReadsPausedCount);
        }

        /// <summary>A recorder the window started, and a touchpad gesture
        /// recording, listen to every device and go on with the window in the
        /// tray: while one listens every device is read, and its end lets the
        /// gate pause again.</summary>
        [Theory]
        [InlineData("window recorder")]
        [InlineData("gesture recorder")]
        public void WhileARecorderListens_EveryDeviceIsRead(string recorder)
        {
            using var rig = new Rig(reported: true, A);
            var row = rig.Pads[A].Row;
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Null(row.InputState);
            bool listens = true;
            if (recorder == "window recorder") rig.Im.WindowRecorderListens = () => listens;
            else rig.Im.SetRecordingTarget(B, 0, null);
            long seq = row.InputStateSeq;
            rig.Pass(3);
            Assert.NotEqual(seq, row.InputStateSeq);
            listens = false;
            if (recorder == "gesture recorder") rig.Im.ClearRecordingTarget();
            rig.Pass(4);
            rig.Pass(5);
            Assert.Null(row.InputState);
        }

        /// <summary>A pass of the focus suspension with a reader of every
        /// device come reads the paused devices, which the suspension's
        /// missing Step 2 would leave with no state.</summary>
        [Fact]
        public void ASuspendedPass_ReadsThePausedDevices_ForAReaderOfEveryDevice()
        {
            using var rig = new Rig(reported: true, A);
            var row = rig.Pads[A].Row;
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Null(row.InputState);
            rig.Im.SuspendWhenBackground = true;
            rig.Im.HostIsForeground = false;
            rig.Im.ReportProgramReaders(1);
            Assert.True(rig.Im.BeginSuspendedPass(() => { }, () => { }));
            Assert.NotNull(row.InputState);
            Assert.Equal(0, rig.Im.ReadsPausedCount);
        }

        /// <summary>The engine's stop lets a reader that waits for a paused
        /// device's next read go, whether or not the engine ran.</summary>
        [Fact]
        public async System.Threading.Tasks.Task TheEnginesStop_LetsAWaitingReaderGo()
        {
            using var rig = new Rig(reported: true, A);
            var row = rig.Pads[A].Row;
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Null(row.InputState);
            rig.Im.ReportProgramReaders(1);
            var waiting = PadForge.Services.Automation.AutomationDevices.UntilRead(row, rig.Im.PausedReadDone);
            Assert.False(waiting.IsCompleted);
            rig.Im.Stop();
            await waiting.WaitAsync(TimeSpan.FromMilliseconds(500));
        }

        /// <summary>In a focus suspension, a connected session that asks for
        /// nothing leaves the rest asleep, a session's read asks and is read on
        /// the rest's next turn, and a program that follows the devices has
        /// them read at the polling rate.</summary>
        [Fact]
        public void InAFocusSuspension_ASessionsReadIsReadOnItsAsk()
        {
            using var rig = new Rig(reported: true, A);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            var (row, pad) = rig.Pads[A];
            rig.Im.SuspendWhenBackground = true;
            rig.Im.HostIsForeground = false;
            Assert.True(rig.Im.BeginSuspendedPass(() => { }, () => { }));
            pad.UpdateButton(5, true);
            rig.Im.ReportProgramReaders(1);
            long seq = row.InputStateSeq;
            rig.Im.RestSuspended(20, rig.Im.RunGenerationForTest, 0);
            Assert.Equal(seq, row.InputStateSeq);
            Assert.False(row.ReadInputState.Buttons[5]);

            var asked = rig.Im.PausedReadDone(row);
            Assert.NotNull(asked);
            Assert.False(asked.IsCompleted);
            rig.Im.RestSuspended(5, rig.Im.RunGenerationForTest, 0);
            Assert.True(asked.IsCompleted);
            Assert.True(row.ReadInputState.Buttons[5]);

            int heard = 0;
            InputManager.AutomationPass = (_, _, _) => heard++;
            Assert.Null(rig.Im.PausedReadDone(row));
            pad.UpdateButton(5, false);
            rig.Im.RestSuspended(5, rig.Im.RunGenerationForTest, 0);
            Assert.False(row.ReadInputState.Buttons[5]);
            Assert.True(heard > 0);
        }

        /// <summary>The focus suspension's read for the programs makes SDL's
        /// update first, with the USIO reopen's step ahead of it under the
        /// loop run's token, as the other two branches do before their reads.
        /// A loop whose run the engine's stop retired takes no step.</summary>
        [Fact]
        public void TheSuspensionsReadForPrograms_UpdatesSdlFirst_AfterTheUsioStep()
        {
            long saved = InputManager.UsioReopenStateForTest;
            try
            {
                using var rig = new Rig(reported: true, A);
                var read = typeof(InputManager).GetMethod("ReadForProgramsWhileSuspended", BindingFlags.NonPublic | BindingFlags.Instance);
                long run = InputManager.NewUsioOwner();
                long other = InputManager.NewUsioOwner();
                // Another loop's off: the step takes the cycle over and writes
                // no hint.
                InputManager.UsioReopenStateForTest = InputManager.UsioOffBy(other);
                read.Invoke(rig.Im, new object[] { rig.Im.RunGenerationForTest + 1, run });
                Assert.Equal(InputManager.UsioOffBy(other), InputManager.UsioReopenStateForTest);
                read.Invoke(rig.Im, new object[] { rig.Im.RunGenerationForTest, run });
                Assert.Equal(InputManager.UsioOffBy(run), InputManager.UsioReopenStateForTest);

                string manager = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "PadForge.App", "Common", "Input", "InputManager.cs")).Replace("\r\n", "\n");
                int head = manager.IndexOf("private void ReadForProgramsWhileSuspended(int generation, long usioOwner)", StringComparison.Ordinal);
                int step = manager.IndexOf("if (Volatile.Read(ref _runGeneration) == generation) AdvanceUsioReopen(usioOwner);\n            SDL_UpdateJoysticks();\n            ResumeReadsWhileSuspended();", Math.Max(head, 0), StringComparison.Ordinal);
                int first = manager.IndexOf("ReadLate(ud);", Math.Max(head, 0), StringComparison.Ordinal);
                Assert.True(head > 0 && step > head && first > step, "the update must come before the reads");
                Assert.Contains("RestSuspended(100, generation, usioOwner);", manager);
            }
            finally
            {
                InputManager.UsioReopenStateForTest = saved;
            }
        }

        private static string RepoRoot()
        {
            var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }

        /// <summary>A read outside Step 2 publishes a Bliss-Box port's state as
        /// Step 2 does, merged with its port: a searching 3.0 adapter's latch
        /// sends all four arrows, which the merge puts at rest.</summary>
        [Fact]
        public void AReadOutsideStep2_MergesABlissBoxPortAsStep2Does()
        {
            const string path = "hid#vid_16d0&pid_0d04#padforge-test-read-outside-step2";
            var portsField = typeof(BlissBoxRuntime).GetField("_ports", BindingFlags.NonPublic | BindingFlags.Static);
            var saved = portsField.GetValue(null);
            // Never started, so no worker runs. Its report 17 is a searching
            // 3.0 adapter's.
            var port = new BlissBoxPort(path, PadForge.Engine.Common.BlissBox.BlissBoxProtocol.PlayerOneProductId, Guid.NewGuid(), 1);
            try
            {
                typeof(PadForge.Engine.Common.BlissBox.BlissBoxSession)
                    .GetField("_info", BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(port.Session, new PadForge.Engine.Common.BlissBox.BlissBoxInfo(0,
                        PadForge.Engine.Common.BlissBox.BlissBoxProtocol.FlagSearching, 3, 0, 1));
                portsField.SetValue(null, new[] { port });
                // A copy of the port read raw, which the merge takes as the
                // port's own row.
                var peer = new PadForge.Engine.RemoteLink.RemotePeerDevice(new PadForge.Engine.RemoteLink.RemotePeerDeviceInfo
                {
                    PeerFingerprintHex = "0123456789abcdef0123456789abcdef", PeerLocalDeviceId = "port", Name = "Port",
                    NumAxes = 8, NumButtons = 16, InputDeviceType = InputDeviceType.Joystick,
                    VendorId = PadForge.Engine.Common.BlissBox.BlissBoxProtocol.VendorId,
                    ProductId = PadForge.Engine.Common.BlissBox.BlissBoxProtocol.PlayerOneProductId,
                });
                var sent = new CustomInputState();
                for (int i = 10; i < 14; i++) sent.Buttons[i] = true;
                Assert.True(peer.ApplyFramePayload(PadForge.Engine.RemoteLink.CustomInputStateCodec.Encode(sent,
                    new PadForge.Engine.RemoteLink.CustomInputStateCodec.Caps(false, false))));
                var row = new UserDevice
                {
                    InstanceGuid = Guid.NewGuid(), Device = peer, IsOnline = true, DevicePath = path,
                    VendorId = PadForge.Engine.Common.BlissBox.BlissBoxProtocol.VendorId,
                    ProdId = PadForge.Engine.Common.BlissBox.BlissBoxProtocol.PlayerOneProductId,
                };
                var im = new InputManager { ReadGateScanInline = true, QuietCountForTest = null };
                typeof(InputManager).GetMethod("ReadLate", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(im, new object[] { row });
                Assert.NotNull(row.ReadInputState);
                for (int i = 10; i < 14; i++) Assert.False(row.ReadInputState.Buttons[i], "arrow button " + i);
                Assert.Same(row.ReadInputState, row.InputState);
            }
            finally
            {
                portsField.SetValue(null, saved);
                port.Dispose();
            }
        }

        /// <summary>A poll loop that outlived its engine's stop, finishing a
        /// pass beside the next engine, takes its plan from the configuration
        /// it read and leaves what a write in place is held against to the
        /// running engine: a device the running engine pauses is read once a
        /// write names it, though the retired loop's plan named it.</summary>
        [Fact]
        public void ARetiredLoopsPlan_LeavesTheWritesHeldAgainstTheRunningEngine()
        {
            using var rig = new Rig(reported: true, A, B);
            var source = new MappingSource { DeviceGuid = C.ToString(), Descriptor = "Button 0" };
            rig.Set(0).Rows.Add(new MappingRow { Target = "ButtonA", Sources = { source } });
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Equal(2, rig.Im.ReadsPausedCount);

            // The configuration comes to name A in place, and the retired
            // loop's pass takes a plan from it before the writer's call after
            // its write. Its engine's stop moved the stamp past the loop's own.
            source.DeviceGuid = A.ToString();
            var retired = new InputManager { ReadGateScanInline = true, QuietCountForTest = null, RunGenerationForTest = 2 };
            retired.ReportWindowShown(false);
            retired.ReportRemoteLinkShared(Array.Empty<Guid>());
            retired.ReportProgramReaders(0);
            var step2 = typeof(InputManager).GetMethod("UpdateInputStates", BindingFlags.NonPublic | BindingFlags.Instance);
            var stamp = typeof(InputManager).GetField("t_runStamp", BindingFlags.NonPublic | BindingFlags.Static);
            var loop = new System.Threading.Thread(() =>
            {
                stamp.SetValue(null, 1);
                step2.Invoke(retired, null);
            });
            loop.Start();
            Assert.True(loop.Join(5000));

            int moved = InputManager.NamesWrittenForTest;
            InputManager.NamesWritten();
            Assert.NotEqual(moved, InputManager.NamesWrittenForTest);
            long seq = rig.Pads[A].Row.InputStateSeq;
            rig.Pass(3);
            Assert.NotEqual(seq, rig.Pads[A].Row.InputStateSeq);
        }

        [Fact]
        public void APausedDevice_PublishesNoState()
        {
            using var rig = new Rig(reported: true, A);
            rig.Im.ReportWindowShown(true);
            rig.Pass(0);
            var row = rig.Pads[A].Row;
            Assert.NotNull(row.InputState);
            rig.Im.ReportWindowShown(false);
            rig.Pass(1);
            Assert.Null(row.InputState);
            Assert.Null(row.ReadInputState);
            Assert.Null(row.OldInputState);
            Assert.Equal(1, rig.Im.ReadsPausedCount);
        }

        /// <summary>The window is shown on pass 3: from then on, the device
        /// that was paused reads as one that came online on pass 3.</summary>
        [Fact]
        public void ADeviceWhoseReadsResume_StartsAsADeviceThatCameOnline()
        {
            const int passes = 8, resume = 3;
            var resumed = new List<(long Seq, CustomInputState State, CustomInputState Old)>();
            using (var rig = new Rig(reported: true, A))
            {
                var row = rig.Pads[A].Row;
                long seq = row.InputStateSeq;
                for (int pass = 0; pass < passes; pass++)
                {
                    if (pass == resume) rig.Im.ReportWindowShown(true);
                    rig.Pass(pass);
                    if (pass >= resume) resumed.Add((row.InputStateSeq - seq, row.InputState?.Clone(), row.OldInputState?.Clone()));
                    else Assert.Equal(seq, row.InputStateSeq);
                }
            }
            var online = new List<(long Seq, CustomInputState State, CustomInputState Old)>();
            using (var rig = new Rig(reported: false, A))
            {
                var row = rig.Pads[A].Row;
                row.IsOnline = false;
                row.InputState = null;
                long seq = row.InputStateSeq;
                for (int pass = 0; pass < passes; pass++)
                {
                    if (pass == resume) row.IsOnline = true;
                    rig.Pass(pass);
                    if (pass >= resume) online.Add((row.InputStateSeq - seq, row.InputState?.Clone(), row.OldInputState?.Clone()));
                }
            }
            Assert.Equal(online.Count, resumed.Count);
            for (int i = 0; i < online.Count; i++)
            {
                Assert.Equal(online[i].Seq, resumed[i].Seq);
                Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(online[i].State, resumed[i].State));
                Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(online[i].Old, resumed[i].Old));
            }
            Assert.Null(resumed[0].Old);
        }

        /// <summary>A device a configuration change names after Step 2 read
        /// the devices reaches Step 3 on that pass, as it did when every
        /// device was read: its first press, on the pass it arrives.</summary>
        [Fact]
        public void ADeviceNamedAfterTheReads_ReachesTheMappingOnThatPass()
        {
            Gamepad Run(bool reported)
            {
                using var rig = new Rig(reported, A, B);
                var map = (Action)Delegate.CreateDelegate(typeof(Action), rig.Im,
                    typeof(InputManager).GetMethod("UpdateOutputStates", BindingFlags.NonPublic | BindingFlags.Instance));
                for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
                rig.Pads[A].Pad.UpdateButton(0, true);
                rig.ReadOnly();
                // The slot names A only now, between the reads and the rows.
                var us = new UserSetting { InstanceGuid = A, MapTo = 0 };
                us.SetPadSetting(new PadSetting());
                SettingsManager.UserSettings.Items.Add(us);
                rig.Set(0).Rows.Add(new MappingRow
                {
                    Target = "ButtonA", LayerMask = "Base",
                    Sources = { new MappingSource { Descriptor = "Button 0", DeviceGuid = A.ToString() } },
                });
                map();
                return us.OutputState;
            }
            var before = Run(reported: false);
            var now = Run(reported: true);
            Assert.True((before.Buttons & Gamepad.A) != 0);
            Assert.Equal(before, now);
        }

        [Theory]
        [InlineData(null, "On")]
        [InlineData("", "On")]
        [InlineData("1", "On")]
        [InlineData("0", "Off")]
        [InlineData("bench", "Bench")]
        [InlineData("BENCH", "Bench")]
        public void TheBenchSwitchReadsItsThreeValues(string value, string expected)
            => Assert.Equal(expected, InputManager.ParseReadGate(value).ToString());

        [Fact]
        public void AConfigurationChange_ReadsEveryDeviceUntilItsScanAnswers()
        {
            using var rig = new Rig(reported: true, A, B);
            rig.Im.ReadGateScanInline = false;
            // With no scan answered yet, every device is read.
            var a = rig.Pads[A].Row;
            var b = rig.Pads[B].Row;
            long seqA = a.InputStateSeq, seqB = b.InputStateSeq;
            rig.Pass(0);
            Assert.NotEqual(seqA, a.InputStateSeq);
            Assert.NotEqual(seqB, b.InputStateSeq);
        }

        private static void Call(InputManager im, string method)
            => typeof(InputManager).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(im, null);

        /// <summary>With every device read by the plan (A, a keyboard, on slot
        /// 0, and no touchpad), the late checks of a pass take no reading of
        /// the configuration: there is nothing a change could resume.</summary>
        [Fact]
        public void WithNothingPaused_TheLateCheckReadsNothing()
        {
            using var rig = new Rig(reported: true, A);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Equal(0, rig.Im.ReadsPausedCount);
            Assert.True(rig.Im.TouchpadsListenForTest);
            int before = rig.Im.LateReadingsForTest;
            rig.Pass(3);
            Call(rig.Im, "CheckReadGateLate");
            Call(rig.Im, "CheckReadGateLate");
            Call(rig.Im, "CheckReadGateLate");
            Assert.Equal(before, rig.Im.LateReadingsForTest);
        }

        /// <summary>A plan that pauses nothing keeps the touchpad reader
        /// listening, as with every device read: no touchpad row is online
        /// then, and one that comes is listed by its first report. A plan
        /// that pauses a device and reads no touchpad stops it.</summary>
        [Fact]
        public void APlanThatPausesNothing_KeepsTheTouchpadReaderListening()
        {
            using var rig = new Rig(reported: true, A, B);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = A, MapTo = 0 });
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Equal(1, rig.Im.ReadsPausedCount);
            Assert.False(rig.Im.TouchpadsListenForTest);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = B, MapTo = 1 });
            for (int pass = 3; pass < 6; pass++) rig.Pass(pass);
            Assert.Equal(0, rig.Im.ReadsPausedCount);
            Assert.True(rig.Im.TouchpadsListenForTest);
        }

        public static IEnumerable<object[]> LateChanges() => new[]
        {
            new object[] { "rows swapped" }, new object[] { "row added" },
            new object[] { "activators swapped" }, new object[] { "activator added" },
            new object[] { "menus swapped" }, new object[] { "menu added" },
            new object[] { "mirror engage device" },
        };

        /// <summary>Each member of a slot's set the key holds, and a haptic
        /// mirror's engage device, changed after Step 2 on the same set: the
        /// late check reads the paused device the change names on that
        /// pass. A list swapped holds as many entries as the one before, so
        /// its reference alone tells the change.</summary>
        [Theory]
        [MemberData(nameof(LateChanges))]
        public void AChangeTheKeyHolds_AfterStep2_ReadsThePausedDevice(string change)
        {
            using var rig = new Rig(reported: true, A, B);
            string a = A.ToString(), c = C.ToString();
            var set = rig.Set(1);
            set.Rows.Add(new MappingRow { Target = "ButtonB", Sources = { new MappingSource { DeviceGuid = c } } });
            set.ShiftActivators.Add(new ShiftActivator { DeviceGuid = c });
            set.Menus.Add(new MenuDefinitionEntry { DeviceGuid = c });
            SettingsManager.SlotCreated[0] = true;
            string engage = C.ToString();
            rig.Im.HapticMirrorEngageConfigProvider = slot => slot == 0
                ? new List<(Guid, int, string, string, int)> { (C, 1, engage, "Button 0", 0) }
                : null;
            Call(rig.Im, "UpdateHapticMirrorEngageStates");
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Equal(2, rig.Im.ReadsPausedCount);
            rig.ReadOnly();
            var row = rig.Pads[A].Row;
            long seq = row.InputStateSeq;
            var namesA = new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = a } } };
            switch (change)
            {
                case "rows swapped": set.Rows = new List<MappingRow> { namesA }; break;
                case "row added": set.Rows.Add(namesA); break;
                case "activators swapped": set.ShiftActivators = new List<ShiftActivator> { new() { DeviceGuid = a } }; break;
                case "activator added": set.ShiftActivators.Add(new ShiftActivator { DeviceGuid = a }); break;
                case "menus swapped": set.Menus = new List<MenuDefinitionEntry> { new() { DeviceGuid = a } }; break;
                case "menu added": set.Menus.Add(new MenuDefinitionEntry { DeviceGuid = a }); break;
                case "mirror engage device":
                    engage = a;
                    typeof(InputManager).GetField("_mirrorEngageCfgRefreshTick", BindingFlags.NonPublic | BindingFlags.Instance)
                        .SetValue(rig.Im, 0L);
                    Call(rig.Im, "UpdateHapticMirrorEngageStates");
                    break;
            }
            Call(rig.Im, "CheckReadGateLate");
            Assert.NotEqual(seq, row.InputStateSeq);
            Assert.NotNull(row.InputState);
        }

        /// <summary>A device Remote Link starts sharing after Step 2 ships its
        /// state in that pass's tick.</summary>
        [Fact]
        public void ADeviceSharedAfterStep2_ShipsInThatPassesTick()
        {
            using var rig = new Rig(reported: true, A);
            for (int pass = 0; pass < 3; pass++) rig.Pass(pass);
            Assert.Equal(1, rig.Im.ReadsPausedCount);
            rig.ReadOnly();
            var row = rig.Pads[A].Row;
            bool shipped = false;
            rig.Im.RemoteLinkPollTick = () => shipped = row.InputState != null;
            rig.Im.ReportRemoteLinkShared(new[] { A });
            rig.Im.TickRemoteLink(timed: false);
            Assert.True(shipped);
        }

        private static UserDevice RowOf(ISdlInputDevice device, int type = InputDeviceType.Keyboard, Guid? guid = null)
            => new() { InstanceGuid = guid ?? Guid.NewGuid(), Device = device, IsOnline = true, CapType = type };

        private static RawInputListener.DeviceInfo Info(IntPtr handle)
            => new() { Handle = handle, Name = "probe", DevicePath = @"\\?\HID#PROBE" + handle.ToInt64() };

        private static T Opened<T>(T wrapper, IntPtr handle) where T : class
        {
            switch (wrapper)
            {
                case SdlKeyboardWrapper k: k.Open(Info(handle)); break;
                case ConsumerControlWrapper c: c.Open(Info(handle)); break;
                case SdlMouseWrapper m: m.Open(Info(handle)); break;
            }
            return wrapper;
        }

        private static readonly Guid PtpMerged = (Guid)typeof(InputManager)
            .GetField("PtpMergedGuid", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        /// <summary>The kinds whose reads may pause, read from the real
        /// rule with no seam: a keyboard, a consumer control, a precision
        /// touchpad, a microphone, a mouse and a touchpad read as a mouse
        /// each have their own family, and a controller has none.</summary>
        [Fact]
        public void EachPausedKind_HasItsFamily_AndAControllerHasNone()
        {
            var one = new IntPtr(0x0A0D3001);
            Assert.Equal(1, InputManager.ReadPauseFamilyOf(RowOf(Opened(new SdlKeyboardWrapper(), one))));
            Assert.Equal(2, InputManager.ReadPauseFamilyOf(RowOf(Opened(new ConsumerControlWrapper(), one))));
            Assert.Equal(3, InputManager.ReadPauseFamilyOf(RowOf(null, InputDeviceType.Touchpad)));
            Assert.Equal(4, InputManager.ReadPauseFamilyOf(RowOf(new MicrophoneInputDevice("gate-probe", "Gate probe"))));
            Assert.Equal(5, InputManager.ReadPauseFamilyOf(RowOf(Opened(new SdlMouseWrapper(), one), InputDeviceType.Mouse)));
            var g = Guid.NewGuid();
            var touchpadMouse = new PadForge.Common.Input.Touchpads.TouchpadMouseDevice("tp-path", "mouse-path", g, "Touchpad", 0, 0, null,
                consume: () => (false, 0, 0, 0, 0));
            Assert.Equal(6, InputManager.ReadPauseFamilyOf(RowOf(touchpadMouse, InputDeviceType.Mouse, g)));

            Assert.Equal(0, InputManager.ReadPauseFamilyOf(RowOf(new SdlDeviceWrapper(), InputDeviceType.Gamepad)));
            Assert.Equal(0, InputManager.ReadPauseFamilyOf(RowOf(new WebControllerDevice("gate-probe", "Gate probe"), InputDeviceType.Gamepad)));
            Assert.Equal(0, InputManager.ReadPauseFamilyOf(RowOf(null, InputDeviceType.Gamepad)));
        }

        /// <summary>The merged rows, read from the real rule with no seam:
        /// the merged keyboard, consumer control and mouse by their
        /// aggregate handles, and the merged precision touchpad by its row.
        /// A device of the same kind on its own handle or row is not
        /// merged, and neither is a kind with no merged row.</summary>
        [Fact]
        public void TheMergedRows_AreTheAggregateHandlesAndTheMergedTouchpad()
        {
            var own = new IntPtr(0x0A0D3002);
            Assert.True(InputManager.IsMergedRowOf(RowOf(Opened(new SdlKeyboardWrapper(), RawInputListener.AggregateKeyboardHandle))));
            Assert.True(InputManager.IsMergedRowOf(RowOf(Opened(new ConsumerControlWrapper(), RawInputListener.AggregateConsumerHandle))));
            Assert.True(InputManager.IsMergedRowOf(RowOf(Opened(new SdlMouseWrapper(), RawInputListener.AggregateMouseHandle), InputDeviceType.Mouse)));
            Assert.True(InputManager.IsMergedRowOf(RowOf(null, InputDeviceType.Touchpad, PtpMerged)));

            Assert.False(InputManager.IsMergedRowOf(RowOf(Opened(new SdlKeyboardWrapper(), own))));
            Assert.False(InputManager.IsMergedRowOf(RowOf(Opened(new ConsumerControlWrapper(), own))));
            Assert.False(InputManager.IsMergedRowOf(RowOf(Opened(new SdlMouseWrapper(), own), InputDeviceType.Mouse)));
            Assert.False(InputManager.IsMergedRowOf(RowOf(null, InputDeviceType.Touchpad)));
            // Each aggregate handle is its own kind's: another kind on it is
            // not merged.
            Assert.False(InputManager.IsMergedRowOf(RowOf(Opened(new SdlKeyboardWrapper(), RawInputListener.AggregateMouseHandle))));
            Assert.False(InputManager.IsMergedRowOf(RowOf(Opened(new SdlMouseWrapper(), RawInputListener.AggregateKeyboardHandle), InputDeviceType.Mouse)));
            Assert.False(InputManager.IsMergedRowOf(RowOf(Opened(new ConsumerControlWrapper(), RawInputListener.AggregateKeyboardHandle))));
            Assert.False(InputManager.IsMergedRowOf(RowOf(new MicrophoneInputDevice("gate-probe", "Gate probe"))));
            Assert.False(InputManager.IsMergedRowOf(RowOf(new SdlDeviceWrapper(), InputDeviceType.Gamepad, PtpMerged)));
        }
    }
}
