using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The device snapshot compare: every field of a device's state, and of
    /// the states it holds, is classed here, and changing any one of them
    /// alone changes the answer to the class's. A field added to any of the
    /// classes fails <see cref="EveryFieldIsClassed"/> until it is classed
    /// here and compared there.
    /// </summary>
    public class DeviceSnapshotCompareTests
    {
        private enum Kind { Input, Sensor, Stamp }

        // Every public instance field and settable property of the snapshot
        // classes, by its owner and name.
        private static readonly Dictionary<string, Kind> s_classes = new()
        {
            ["CustomInputState.Axis"] = Kind.Input,
            ["CustomInputState.Sliders"] = Kind.Input,
            ["CustomInputState.Povs"] = Kind.Input,
            ["CustomInputState.Buttons"] = Kind.Input,
            ["CustomInputState.Gyro"] = Kind.Sensor,
            ["CustomInputState.Accel"] = Kind.Sensor,
            ["CustomInputState.AccelAux"] = Kind.Sensor,
            ["CustomInputState.GyroAux"] = Kind.Sensor,
            ["CustomInputState.JoyConIrIntensity"] = Kind.Input,
            ["CustomInputState.RingConStrain"] = Kind.Input,
            ["CustomInputState.JoyCon2MouseDX"] = Kind.Input,
            ["CustomInputState.JoyCon2MouseDY"] = Kind.Input,
            ["CustomInputState.MouseRawDX"] = Kind.Input,
            ["CustomInputState.MouseRawDY"] = Kind.Input,
            ["CustomInputState.MouseRawWheel"] = Kind.Input,
            ["CustomInputState.MouseRawWheelH"] = Kind.Input,
            ["CustomInputState.CapSense"] = Kind.Input,
            ["CustomInputState.NfcTag"] = Kind.Input,
            ["CustomInputState.BatteryPercent"] = Kind.Input,
            ["CustomInputState.BatteryCharging"] = Kind.Input,
            ["CustomInputState.OwnButtonSixteen"] = Kind.Input,
            ["CustomInputState.RelativeTotals"] = Kind.Input,
            ["TouchpadInputState.MaxFingers"] = Kind.Input,
            ["TouchpadInputState.Clicked"] = Kind.Input,
            ["TouchpadInputState.FingerX"] = Kind.Input,
            ["TouchpadInputState.FingerY"] = Kind.Input,
            ["TouchpadInputState.FingerPressure"] = Kind.Input,
            ["TouchpadInputState.FingerDown"] = Kind.Input,
            ["TouchpadInputState.FingerContactId"] = Kind.Input,
            ["MidiInputState.Notes"] = Kind.Input,
            ["MidiInputState.Cc"] = Kind.Input,
            ["MidiInputState.CcUp"] = Kind.Input,
            ["MidiInputState.CcDown"] = Kind.Input,
            ["MidiInputState.PitchBend"] = Kind.Input,
            ["AnalogKeyInputState.Count"] = Kind.Input,
            ["AnalogKeyInputState.Codes"] = Kind.Input,
            ["AnalogKeyInputState.Depths"] = Kind.Input,
            ["AnalogKeyInputState.ReadStamps"] = Kind.Stamp,
            ["WiiIrState.X"] = Kind.Input,
            ["WiiIrState.Y"] = Kind.Input,
            ["WiiIrState.Detected"] = Kind.Input,
            ["WiiIrState.Calibrated"] = Kind.Input,
        };

        // The fields that hold another snapshot class, which are classed
        // field by field through it.
        private static readonly HashSet<string> s_holders = new()
        {
            "CustomInputState.Touchpads", "CustomInputState.Midi", "CustomInputState.AnalogKeys", "CustomInputState.Ir",
        };

        private static readonly Type[] s_types =
        {
            typeof(CustomInputState), typeof(TouchpadInputState), typeof(MidiInputState),
            typeof(AnalogKeyInputState), typeof(WiiIrState),
        };

        private static IEnumerable<MemberInfo> Members(Type t) =>
            t.GetFields(BindingFlags.Public | BindingFlags.Instance).Cast<MemberInfo>()
                .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite));

        [Fact]
        public void EveryFieldIsClassed()
        {
            var seen = new HashSet<string>();
            foreach (var t in s_types)
                foreach (var m in Members(t))
                {
                    string key = t.Name + "." + m.Name;
                    seen.Add(key);
                    Assert.True(s_classes.ContainsKey(key) || s_holders.Contains(key),
                        $"{key} is not classed. Class it here and compare it in DeviceSnapshotCompare.");
                }
            foreach (var key in s_classes.Keys.Concat(s_holders))
                Assert.True(seen.Contains(key), $"{key} is classed here but no longer exists.");
        }

        /// <summary>A state with every field set to distinctive values: two
        /// touchpads of three fingers, MIDI, analog keys with read stamps,
        /// capsense and NFC.</summary>
        private static CustomInputState Full()
        {
            var s = new CustomInputState();
            for (int i = 0; i < s.Axis.Length; i++) s.Axis[i] = 1000 + i;
            for (int i = 0; i < s.Sliders.Length; i++) s.Sliders[i] = 2000 + i;
            for (int i = 0; i < s.Povs.Length; i++) s.Povs[i] = 9000;
            for (int i = 0; i < s.Buttons.Length; i += 3) s.Buttons[i] = true;
            s.Gyro[0] = 0.5f; s.Accel[1] = 9.8f; s.AccelAux[2] = 1.5f; s.GyroAux[0] = 2.5f;
            s.Touchpads = new[] { new TouchpadInputState(3), new TouchpadInputState(3) };
            foreach (var pad in s.Touchpads)
            {
                pad.Clicked = true;
                for (int f = 0; f < 3; f++)
                {
                    pad.FingerX[f] = 0.1f * (f + 1);
                    pad.FingerY[f] = 0.2f * (f + 1);
                    pad.FingerPressure[f] = 0.3f;
                    pad.FingerDown[f] = f != 1;
                    pad.FingerContactId[f] = 40 + f;
                }
            }
            s.Midi = new MidiInputState();
            s.Midi.Notes[60] = true; s.Midi.Cc[7] = 100; s.Midi.CcUp[3] = true; s.Midi.CcDown[4] = true; s.Midi.PitchBend = 40000;
            s.AnalogKeys = new AnalogKeyInputState { ReadStamps = new int[AnalogKeyInputState.CodeCount] };
            s.AnalogKeys.Set(0x04, 0.5f);
            s.AnalogKeys.Set(0x05, 0.75f);
            s.Ir = new WiiIrState { X = 0.25f, Y = -0.5f, Detected = true, Calibrated = true };
            s.JoyConIrIntensity = 0.4f; s.RingConStrain = -0.2f; s.JoyCon2MouseDX = 3f; s.JoyCon2MouseDY = -4f;
            s.MouseRawDX = 5; s.MouseRawDY = -6; s.MouseRawWheel = 120; s.MouseRawWheelH = -120;
            s.CapSense = new[] { true, false, true, false };
            s.NfcTag = new[] { true, false, true };
            s.BatteryPercent = 80; s.BatteryCharging = true; s.OwnButtonSixteen = true;
            s.RelativeTotals = new[] { 3, CustomInputState.NoTotal, -4L };
            return s;
        }

        /// <summary>The object of <paramref name="s"/> that owns a field of
        /// type <paramref name="owner"/>: the state, its last touchpad, its
        /// MIDI or its analog keys.</summary>
        private static object OwnerIn(CustomInputState s, Type owner) =>
            owner == typeof(CustomInputState) ? s
            : owner == typeof(TouchpadInputState) ? s.Touchpads[^1]
            : owner == typeof(MidiInputState) ? s.Midi
            : owner == typeof(AnalogKeyInputState) ? s.AnalogKeys
            : throw new InvalidOperationException(owner.Name);

        /// <summary>A value one step from <paramref name="value"/>, or for an
        /// array a copy with its first or last element stepped
        /// (<paramref name="first"/>).</summary>
        private static object Stepped(object value, bool first)
        {
            switch (value)
            {
                case int i: return i + 1;
                case float f: return f + 1f;
                case bool b: return !b;
                case int[] a: { var c = (int[])a.Clone(); c[first ? 0 : ^1]++; return c; }
                case float[] a: { var c = (float[])a.Clone(); c[first ? 0 : ^1] += 1f; return c; }
                case bool[] a: { var c = (bool[])a.Clone(); c[first ? 0 : ^1] = !c[first ? 0 : ^1]; return c; }
                case byte[] a: { var c = (byte[])a.Clone(); c[first ? 0 : ^1]++; return c; }
                case long[] a: { var c = (long[])a.Clone(); c[first ? 0 : ^1]++; return c; }
                default: throw new InvalidOperationException("no step for " + value?.GetType().Name);
            }
        }

        private static SnapshotDifference Expected(Kind kind) =>
            kind == Kind.Input ? SnapshotDifference.Input : SnapshotDifference.SensorsOnly;

        public static IEnumerable<object[]> Leaves() =>
            s_classes.Keys.SelectMany(key => new[] { new object[] { key, true }, new object[] { key, false } });

        [Theory]
        [MemberData(nameof(Leaves))]
        public void ChangingOneFieldAlone_GivesItsClass(string key, bool first)
        {
            var a = Full();
            var b = a.Clone();
            Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(a, b));

            string typeName = key[..key.IndexOf('.')];
            string name = key[(key.IndexOf('.') + 1)..];
            var owner = s_types.Single(t => t.Name == typeName);
            if (owner == typeof(WiiIrState))
            {
                object ir = b.Ir;
                var field = owner.GetField(name);
                field.SetValue(ir, Stepped(field.GetValue(ir), first));
                b.Ir = (WiiIrState)ir;
            }
            else if (key == "AnalogKeyInputState.ReadStamps")
            {
                // The stamps travel by reference: a copy of equal content
                // is another row's array.
                b.AnalogKeys.ReadStamps = (int[])a.AnalogKeys.ReadStamps.Clone();
            }
            else
            {
                object target = OwnerIn(b, owner);
                var member = Members(owner).Single(m => m.Name == name);
                if (member is FieldInfo f) f.SetValue(target, Stepped(f.GetValue(target), first));
                else ((PropertyInfo)member).SetValue(target, Stepped(((PropertyInfo)member).GetValue(target), first));
            }

            var expected = Expected(s_classes[key]);
            Assert.Equal(expected, DeviceSnapshotCompare.Compare(a, b));
            Assert.Equal(expected, DeviceSnapshotCompare.Compare(b, a));
        }

        [Fact]
        public void AStampWrittenIntoTheRowsOwnArray_IsNoChange()
        {
            var a = Full();
            var b = a.Clone();
            Assert.Same(a.AnalogKeys.ReadStamps, b.AnalogKeys.ReadStamps);
            b.AnalogKeys.Read(0x04);
            Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(a, b));
        }

        [Fact]
        public void FloatsCompareByTheirBits()
        {
            var a = Full();
            var b = a.Clone();
            a.Touchpads[0].FingerX[0] = 0f;
            b.Touchpads[0].FingerX[0] = -0f;
            Assert.Equal(SnapshotDifference.Input, DeviceSnapshotCompare.Compare(a, b));
            b.Touchpads[0].FingerX[0] = 0f;
            a.Gyro[0] = b.Gyro[0] = float.NaN;
            Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(a, b));
            b.Gyro[0] = -0f;
            a.Gyro[0] = 0f;
            Assert.Equal(SnapshotDifference.SensorsOnly, DeviceSnapshotCompare.Compare(a, b));
        }

        [Fact]
        public void AHeldStateThatComesOrGoes_IsInput()
        {
            var a = Full();
            Assert.Equal(SnapshotDifference.None, DeviceSnapshotCompare.Compare(null, null));
            Assert.Equal(SnapshotDifference.Input, DeviceSnapshotCompare.Compare(a, null));
            Assert.Equal(SnapshotDifference.Input, DeviceSnapshotCompare.Compare(null, a));
            foreach (Action<CustomInputState> drop in new Action<CustomInputState>[]
            {
                s => s.Touchpads = null, s => s.Touchpads[1] = null, s => s.Midi = null,
                s => s.AnalogKeys = null, s => s.CapSense = null, s => s.NfcTag = null, s => s.RelativeTotals = null,
                s => s.Touchpads = new[] { s.Touchpads[0] }, s => s.CapSense = new bool[5],
            })
            {
                var b = a.Clone();
                drop(b);
                Assert.Equal(SnapshotDifference.Input, DeviceSnapshotCompare.Compare(a, b));
                Assert.Equal(SnapshotDifference.Input, DeviceSnapshotCompare.Compare(b, a));
            }
        }

        [Fact]
        public void AFreshStateEqualsAnother()
            => Assert.Equal(SnapshotDifference.None,
                DeviceSnapshotCompare.Compare(new CustomInputState(), new CustomInputState()));
    }
}
