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
    }
}
