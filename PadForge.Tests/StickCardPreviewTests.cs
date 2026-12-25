using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The stick cards of an Xbox or PlayStation controller show what the
    /// controller's mappings take from the picked device, and Calibrate
    /// Center and Calibrate Boundary measure that. They read the device's
    /// axes 0, 1, 3 and 4, so with swapped sticks, a wheel or a joystick a
    /// card showed and measured another control than the one its stick sends.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class StickCardPreviewTests
    {
        private static readonly Guid A = new("5a1c0de0-0000-4000-8000-00000000000a");
        private static readonly Guid B = new("5a1c0de0-0000-4000-8000-00000000000b");
        private static readonly string[] s_targets = { "LeftThumbAxisX", "LeftThumbAxisY", "RightThumbAxisX", "RightThumbAxisY" };

        private static MappingSource Src(Guid device, string input, bool invert = false)
            => new() { Kind = "Direct", DeviceGuid = device.ToString(), Descriptor = input, Invert = invert };

        private static MappingRow Row(string target, string combine, params MappingSource[] sources)
            => new() { Target = target, LayerMask = "Base", CombineMode = combine, Sources = sources.ToList() };

        private static MappingSet Set(params MappingRow[] rows)
        {
            var set = new MappingSet();
            foreach (var row in rows) set.Rows.Add(row);
            return set;
        }

        /// <summary>The values the cards get for a device of the rig.</summary>
        private static short[] Card(SlotQuietTests.Rig rig, int device)
            => Sticks(InputService.BuildPerDevicePreview(rig.Pads[device].Row.InstanceGuid, rig.Pads[device].Setting,
                onlyDevice: rig.Pads.Count == 1));

        private static short[] Sticks(Gamepad gp) => new[] { gp.ThumbLX, gp.ThumbLY, gp.ThumbRX, gp.ThumbRY };

        /// <summary>Each stick sends the other one: the left card follows the
        /// right stick and the right card the left one.</summary>
        [Fact]
        public void ACardFollowsTheStickItsMappingsTake()
        {
            using var rig = new SlotQuietTests.Rig(new[] { A }, Set(
                Row("LeftThumbAxisX", "", Src(A, "Axis 3")), Row("LeftThumbAxisY", "", Src(A, "Axis 4")),
                Row("RightThumbAxisX", "", Src(A, "Axis 0")), Row("RightThumbAxisY", "", Src(A, "Axis 1"))), () => new PadSetting());
            rig.Pads[0].Pad.UpdateAxis(3, 65535); // the right stick to the right
            rig.Pads[0].Pad.UpdateAxis(1, 0);     // the left stick up
            rig.Pass();
            var card = Card(rig, 0);
            Assert.InRange(card[0], 32700, 32767);
            Assert.InRange(card[1], -64, 64);
            Assert.InRange(card[2], -64, 64);
            Assert.InRange(card[3], 32700, 32767);
        }

        /// <summary>A wheel whose turn drives the left stick: its pedals lie
        /// on the axes of a gamepad's right stick, whose card rests.</summary>
        [Fact]
        public void ACardOfAStickWithNoInputRests()
        {
            using var rig = new SlotQuietTests.Rig(new[] { A }, Set(Row("LeftThumbAxisX", "", Src(A, "Axis 0"))), () => new PadSetting());
            rig.Pads[0].Pad.UpdateAxis(0, 0);
            rig.Pads[0].Pad.UpdateAxis(3, 65535);
            rig.Pads[0].Pad.UpdateAxis(4, 65535);
            rig.Pass();
            var card = Card(rig, 0);
            Assert.InRange(card[0], -32768, -32700);
            Assert.Equal(new short[] { 0, 0, 0 }, card.Skip(1));
        }

        /// <summary>Two devices on one controller: a row that takes both is
        /// one value for the controller, and each device's card shows what
        /// that device gives to it. A row that takes one of them rests on
        /// the other's card.</summary>
        [Fact]
        public void EachDeviceShowsItsOwnShare()
        {
            using var rig = new SlotQuietTests.Rig(new[] { A, B }, Set(
                Row("LeftThumbAxisX", "", Src(A, "Axis 0"), Src(B, "Axis 0")),
                Row("RightThumbAxisX", "", Src(B, "Axis 3"))), () => new PadSetting());
            rig.Pads[0].Pad.UpdateAxis(0, 65535);
            rig.Pads[1].Pad.UpdateAxis(0, 16384);
            rig.Pads[0].Pad.UpdateAxis(3, 0);
            rig.Pads[1].Pad.UpdateAxis(3, 65535);
            rig.Pass();
            var first = Card(rig, 0);
            var second = Card(rig, 1);
            Assert.InRange(first[0], 32700, 32767);
            Assert.InRange(second[0], -16500, -16300);
            Assert.Equal(0, first[2]);
            Assert.InRange(second[2], 32700, 32767);
        }

        /// <summary>A formula reads each input under the letter of its place,
        /// the other device's inputs at rest.</summary>
        [Fact]
        public void AFormulaKeepsItsLettersOnEachDevicesCard()
        {
            var row = Row("LeftThumbAxisX", "Custom", Src(A, "Axis 0"), Src(B, "Axis 0"));
            row.CombineExpression = "a * 0.25 + b * 0.5";
            using var rig = new SlotQuietTests.Rig(new[] { A, B }, Set(row), () => new PadSetting());
            rig.Pads[0].Pad.UpdateAxis(0, 65535);
            rig.Pads[1].Pad.UpdateAxis(0, 65535);
            rig.Pass();
            Assert.InRange(Card(rig, 0)[0], 8150, 8200);
            Assert.InRange(Card(rig, 1)[0], 16350, 16390);
        }

        /// <summary>A row of several inputs that are all one device's: that
        /// device's share is the row's value as the engine computes it, for
        /// every way of combining, with opposite pairs, halves, a held
        /// Invert on Hold and inputs of every shape. The other device's card
        /// rests.</summary>
        [Fact]
        public void ADevicesShareIsReckonedAsTheEngineReckonsTheRow()
        {
            string[] modes = { "", "MaxAbs", "Sum", "Average", "Custom" };
            string[] inputs = { "Axis 0", "Axis 1", "Axis 2", "Axis 3", "Axis 4", "Slider 0", "Button 0", "Button 1", "Button 2", "POV 0 Up", "POV 0 Left" };
            string[] formulas = { "a + b", "b * 0.5", "a - b", "max(a, b)", "abs(a) - b" };
            var rng = new Random(20261225);
            int moved = 0;
            for (int round = 0; round < 300; round++)
            {
                var rows = new List<MappingRow>();
                foreach (string target in s_targets)
                {
                    var sources = Enumerable.Range(0, rng.Next(2, 4)).Select(_ =>
                    {
                        var src = Src(A, inputs[rng.Next(inputs.Length)], rng.Next(2) == 0);
                        src.HalfAxis = rng.Next(4) == 0;
                        src.Bidirectional = rng.Next(5) == 0;
                        src.Sensitivity = 0.5 + rng.NextDouble();
                        return src;
                    }).ToList();
                    if (rng.Next(3) == 0)
                        sources.Insert(rng.Next(2, sources.Count + 1), new MappingSource { Kind = "InvertOnHold", DeviceGuid = A.ToString(), ParamModifier = "Button 5" });
                    var row = Row(target, modes[rng.Next(modes.Length)], sources.ToArray());
                    row.CombineExpression = formulas[rng.Next(formulas.Length)];
                    row.SuppressBipolarPair = rng.Next(2) == 0;
                    rows.Add(row);
                }
                using var rig = new SlotQuietTests.Rig(new[] { A, B }, Set(rows.ToArray()), () => new PadSetting());
                foreach (var (_, pad, _) in rig.Pads)
                {
                    for (int axis = 0; axis < 6; axis++) pad.UpdateAxis(axis, rng.Next(0, 65536));
                    foreach (int button in new[] { 0, 1, 2, 5 }) pad.UpdateButton(button, rng.Next(2) == 0);
                }
                rig.Pass();
                var engine = Sticks(rig.Pads[0].Setting.RawMappedState);
                Assert.Equal(engine, Card(rig, 0));
                Assert.Equal(new short[4], Card(rig, 1));
                moved += engine.Count(v => v != 0);
            }
            Assert.True(moved > 600, "sticks off center: " + moved);
        }
    }
}
