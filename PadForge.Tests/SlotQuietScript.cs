using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// One script through the pipeline twice, with the quiet slots off and
    /// on, every setting's outputs, the combined state and the touchpad
    /// click compared on every pass. A script makes its changes before the
    /// pass it names.
    /// </summary>
    internal static class SlotQuietScript
    {
        internal readonly record struct Frame(Gamepad[] Outputs, Gamepad[] Raws, Gamepad Combined, bool Click, bool Skipped);

        /// <summary>Given the rig, what the script does before each pass.</summary>
        internal delegate Action<int> Script(SlotQuietTests.Rig rig);

        /// <param name="reuse">False: the quiet slots off.</param>
        /// <param name="engine">With <paramref name="reuse"/>, true runs the
        /// engine's own switch and the readers' reports the script makes,
        /// false turns the reuse on through the test seam.</param>
        internal static List<Frame> Run(Guid[] guids, Func<MappingSet> set, Script script, int passes, bool reuse, bool engine)
        {
            using var rig = new SlotQuietTests.Rig(guids, set(), () => new PadSetting());
            try
            {
                rig.Im.SlotQuietForTest = !reuse ? InputManager.SlotQuietMode.Off
                    : engine ? null : InputManager.SlotQuietMode.On;
                var step = script(rig);
                var frames = new List<Frame>();
                for (int pass = 0; pass < passes; pass++)
                {
                    step(pass);
                    rig.Pass();
                    frames.Add(new Frame(
                        rig.Pads.Select(p => p.Setting.OutputState).ToArray(),
                        rig.Pads.Select(p => p.Setting.RawMappedState).ToArray(),
                        rig.Im.CombinedOutputStates[0],
                        rig.Im.SlotRawTouchpadClick[0],
                        rig.Im.SlotSkippedForTest(0)));
                }
                return frames;
            }
            finally
            {
                lock (InputManager.PendingDeviceGuidMigrationsLock)
                    InputManager.PendingDeviceGuidMigrations.Clear();
            }
        }

        /// <summary>Runs the script with the reuse off and on and holds every
        /// pass to the same outputs. Returns the passes the reuse skipped.</summary>
        internal static List<int> Compare(Guid[] guids, Func<MappingSet> set, Script script, int passes, bool engine)
            => Compare(guids, set, script, passes, engine, out _);

        /// <param name="full">The run with the reuse off.</param>
        internal static List<int> Compare(Guid[] guids, Func<MappingSet> set, Script script, int passes, bool engine,
            out List<Frame> full)
        {
            full = Run(guids, set, script, passes, reuse: false, engine);
            var quiet = Run(guids, set, script, passes, reuse: true, engine);
            var skipped = new List<int>();
            for (int pass = 0; pass < passes; pass++)
            {
                for (int d = 0; d < full[pass].Outputs.Length; d++)
                {
                    Assert.True(InputManager.SameGamepad(full[pass].Outputs[d], quiet[pass].Outputs[d]),
                        $"pass {pass} device {d}: {InputManager.FirstGamepadDifference(full[pass].Outputs[d], quiet[pass].Outputs[d])}");
                    Assert.True(InputManager.SameGamepad(full[pass].Raws[d], quiet[pass].Raws[d]),
                        $"pass {pass} device {d} raw: {InputManager.FirstGamepadDifference(full[pass].Raws[d], quiet[pass].Raws[d])}");
                }
                Assert.True(InputManager.SameGamepad(full[pass].Combined, quiet[pass].Combined), $"pass {pass} combined");
                Assert.Equal(full[pass].Click, quiet[pass].Click);
                Assert.False(full[pass].Skipped);
                if (quiet[pass].Skipped) skipped.Add(pass);
            }
            return skipped;
        }

        /// <summary>An online web pad the slot has no setting for, which
        /// only a pinned source reads.</summary>
        internal static WebControllerDevice AddUnassignedPad(Guid guid)
        {
            var pad = new WebControllerDevice(guid.ToString(), "Quiet slot pinned probe") { HasRumble = false };
            pad.SetConnected(true);
            SettingsManager.UserDevices.Items.Add(new UserDevice
            {
                InstanceGuid = guid, Device = pad, IsOnline = true, CapType = InputDeviceType.Gamepad,
                VendorId = 0x045E, ProdId = 0x0B13,
            });
            return pad;
        }

        internal static MappingRow Row(string target, string descriptor, string device = "")
            => new() { Target = target, LayerMask = "Base", Sources = { new MappingSource { Descriptor = descriptor, DeviceGuid = device } } };
    }
}
