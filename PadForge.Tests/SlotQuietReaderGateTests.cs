using System;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The quiet slots under the engine's own switch, with no test seam: the
    /// window's report and the program sessions' report turn the reuse off
    /// and on, a row edited in place while the window is shown is decided on
    /// again at its hide, and a device whose list of inputs is swapped runs
    /// the rows. Each script runs with the reuse off and on, every pass
    /// compared.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SlotQuietReaderGateTests
    {
        private static readonly Guid Pad = new("5a000000-0000-4000-8000-0000000000a5");

        private static MappingSet Set()
        {
            var set = new MappingSet();
            set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
            return set;
        }

        private static void Reported(SlotQuietTests.Rig rig)
        {
            rig.Im.ReadGateScanInline = true;
            rig.Im.ReportRemoteLinkShared(Array.Empty<Guid>());
            rig.Im.ReportProgramReaders(0);
        }

        /// <summary>The row's source moved, in place, to a button already
        /// held: only running the rows shows it.</summary>
        private static void EditInPlace() => SettingsManager.SlotMappingSets[0].Rows[0].Sources[0].Descriptor = "Button 1";

        [Fact]
        public void WhileTheWindowIsShown_AnEditInPlaceReachesTheOutputs()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, Set, rig =>
            {
                Reported(rig);
                return pass =>
                {
                    if (pass == 0) rig.Im.ReportWindowShown(false);
                    if (pass == 5) rig.Im.ReportWindowShown(true);
                    if (pass == 6) rig.Pads[0].Pad.UpdateButton(1, true);
                    if (pass == 9) EditInPlace();
                    if (pass == 12) rig.Im.ReportWindowShown(false);
                };
            }, 18, engine: true);
            Assert.Contains(3, skipped);
            Assert.DoesNotContain(skipped, p => p >= 5 && p < 12);
            Assert.Contains(16, skipped);
        }

        [Fact]
        public void WhileAProgramSessionIsLive_AnEditInPlaceReachesTheOutputs()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, Set, rig =>
            {
                Reported(rig);
                return pass =>
                {
                    if (pass == 0) rig.Im.ReportWindowShown(false);
                    if (pass == 5) rig.Im.ReportProgramReaders(1);
                    if (pass == 6) rig.Pads[0].Pad.UpdateButton(1, true);
                    if (pass == 9) EditInPlace();
                    if (pass == 12) rig.Im.ReportProgramReaders(0);
                };
            }, 18, engine: true);
            Assert.Contains(3, skipped);
            Assert.DoesNotContain(skipped, p => p >= 5 && p < 12);
            Assert.Contains(16, skipped);
        }

        /// <summary>The edit, made while the window is shown, swaps a row's
        /// sources in place for a count that rises while its key is held. The
        /// hide decides the slot again, so it runs its rows and the count
        /// rises with no input moving.</summary>
        [Fact]
        public void AnEditInPlaceWhileShown_IsDecidedOnAtTheHide()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, () =>
            {
                var set = Set();
                set.Rows.Add(SlotQuietScript.Row("RightThumbAxisY", "Axis 3"));
                return set;
            }, rig =>
            {
                Reported(rig);
                return pass =>
                {
                    if (pass == 0) rig.Im.ReportWindowShown(false);
                    if (pass == 5) rig.Im.ReportWindowShown(true);
                    if (pass == 7)
                    {
                        string pad = Pad.ToString();
                        SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == "RightThumbAxisY").Sources =
                            new System.Collections.Generic.List<MappingSource>
                            {
                                new()
                                {
                                    Kind = "Incremental", DeviceGuid = pad, Descriptor = "", ParamUp = "Button 6", ParamDown = "Button 7",
                                    ParamUpDeviceGuid = pad, ParamDownDeviceGuid = pad, ParamRate = 0.5, ParamMin = -1, ParamMax = 1,
                                },
                            };
                    }
                    if (pass == 8) rig.Pads[0].Pad.UpdateButton(6, true);
                    if (pass == 9) rig.Im.ReportWindowShown(false);
                };
            }, 16, engine: true, out var full);
            Assert.NotEqual(full[10].Outputs[0].ThumbRY, full[14].Outputs[0].ThumbRY);
            Assert.Contains(3, skipped);
            Assert.DoesNotContain(skipped, p => p >= 5);
        }

        /// <summary>The user's controller database rows, which place a
        /// device's inputs in the gamepad layout, are replaced as a whole on
        /// a change: the slot is decided again and settles again.</summary>
        [Fact]
        public void AControllerDatabaseChange_DecidesTheSlotAgain()
        {
            var before = ControllerDatabaseMine.Current;
            try
            {
                var skipped = SlotQuietScript.Compare(new[] { Pad }, Set, rig => pass =>
                {
                    if (pass == 5)
                        ControllerDatabaseMine.Current = (ControllerDatabaseMine)typeof(ControllerDatabaseMine)
                            .GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0]
                            .Invoke(new object[] { Array.Empty<ControllerDatabaseMineRow>(), Array.Empty<ControllerDatabaseBefore>() });
                }, 10, engine: false);
                Assert.Contains(4, skipped);
                Assert.DoesNotContain(5, skipped);
                Assert.DoesNotContain(6, skipped);
                Assert.Contains(7, skipped);
            }
            finally { ControllerDatabaseMine.Current = before; }
        }

        /// <summary>Read Bliss-Box Adapters turned on and off again, which
        /// changes how a port's row is read once Step 1 reopens it: the slot
        /// is decided again and settles again. The switch's setter writes the
        /// flag and its count and opens nothing. A port opens only in Step 1,
        /// which this rig does not run, and its HID handle goes through
        /// DirectDeviceAccess, which the test host refuses
        /// (DeviceOutputOffLimits).</summary>
        [Fact]
        public void ABlissBoxSwitchChange_DecidesTheSlotAgain()
        {
            bool before = BlissBoxRuntime.Enabled;
            try
            {
                var skipped = SlotQuietScript.Compare(new[] { Pad }, Set, rig => pass =>
                {
                    if (pass == 5)
                    {
                        BlissBoxRuntime.Enabled = !before;
                        BlissBoxRuntime.Enabled = before;
                    }
                }, 10, engine: false);
                Assert.Contains(4, skipped);
                Assert.DoesNotContain(5, skipped);
                Assert.DoesNotContain(6, skipped);
                Assert.Contains(7, skipped);
            }
            finally { BlissBoxRuntime.Enabled = before; }
        }

        [Fact]
        public void ADeviceWhoseInputsAreSwapped_RunsTheRows()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, Set, rig =>
            {
                var row = rig.Pads[0].Row;
                return pass =>
                {
                    if (pass == 5) row.DeviceObjects = row.DeviceObjects?.ToArray() ?? Array.Empty<DeviceObjectItem>();
                    if (pass == 9) row.CapType = PadForge.Engine.InputDeviceType.Joystick;
                };
            }, 14, engine: false);
            Assert.Contains(4, skipped);
            Assert.DoesNotContain(5, skipped);
            Assert.Contains(6, skipped);
            Assert.DoesNotContain(9, skipped);
            Assert.Contains(10, skipped);
        }
    }
}
