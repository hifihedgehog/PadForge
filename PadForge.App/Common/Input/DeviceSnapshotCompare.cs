using System;
using System.Runtime.InteropServices;
using PadForge.Engine;

namespace PadForge.Common.Input
{
    /// <summary>How a device's snapshot differs from another of the same
    /// device.</summary>
    internal enum SnapshotDifference
    {
        /// <summary>Every field is equal, a float only when its bits are.</summary>
        None,

        /// <summary>Only the motion sensors (<see cref="CustomInputState.Gyro"/>,
        /// <see cref="CustomInputState.Accel"/>, <see cref="CustomInputState.AccelAux"/>,
        /// <see cref="CustomInputState.GyroAux"/>) or the analog keys' read
        /// stamps differ. The stamps are an array of times held by
        /// reference (<see cref="AnalogKeyInputState.ReadStamps"/>), so only
        /// another array differs.</summary>
        SensorsOnly,

        /// <summary>Some other field differs.</summary>
        Input,
    }

    /// <summary>
    /// Compares two snapshots of one device field by field: every field of
    /// <see cref="CustomInputState"/> and of the states it holds. A float is
    /// equal only when its bits are, so 0 and -0 differ, and a NaN equals
    /// the same NaN. Allocates nothing. A field added to any of the classes
    /// without joining this compare fails DeviceSnapshotCompareTests the day
    /// it lands.
    /// </summary>
    internal static class DeviceSnapshotCompare
    {
        internal static SnapshotDifference Compare(CustomInputState a, CustomInputState b)
        {
            if (ReferenceEquals(a, b)) return SnapshotDifference.None;
            if (a == null || b == null) return SnapshotDifference.Input;

            if (!Same(a.Axis, b.Axis) || !Same(a.Sliders, b.Sliders) || !Same(a.Povs, b.Povs)
                || !Same(a.Buttons, b.Buttons)
                || !Same(a.CapSense, b.CapSense) || !Same(a.NfcTag, b.NfcTag)
                || a.MouseRawDX != b.MouseRawDX || a.MouseRawDY != b.MouseRawDY
                || a.MouseRawWheel != b.MouseRawWheel || a.MouseRawWheelH != b.MouseRawWheelH
                || !Same(a.JoyConIrIntensity, b.JoyConIrIntensity) || !Same(a.RingConStrain, b.RingConStrain)
                || !Same(a.JoyCon2MouseDX, b.JoyCon2MouseDX) || !Same(a.JoyCon2MouseDY, b.JoyCon2MouseDY)
                || !Same(a.Ir.X, b.Ir.X) || !Same(a.Ir.Y, b.Ir.Y)
                || a.Ir.Detected != b.Ir.Detected || a.Ir.Calibrated != b.Ir.Calibrated
                || a.BatteryPercent != b.BatteryPercent || a.BatteryCharging != b.BatteryCharging
                || a.OwnButtonSixteen != b.OwnButtonSixteen || !Same(a.RelativeTotals, b.RelativeTotals))
                return SnapshotDifference.Input;

            bool stamps = false;
            if (!SamePads(a.Touchpads, b.Touchpads)
                || !SameMidi(a.Midi, b.Midi)
                || !SameKeys(a.AnalogKeys, b.AnalogKeys, ref stamps))
                return SnapshotDifference.Input;

            if (stamps
                || !Same(a.Gyro, b.Gyro) || !Same(a.Accel, b.Accel)
                || !Same(a.AccelAux, b.AccelAux) || !Same(a.GyroAux, b.GyroAux))
                return SnapshotDifference.SensorsOnly;
            return SnapshotDifference.None;
        }

        private static bool SamePads(TouchpadInputState[] a, TouchpadInputState[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                var pa = a[i];
                var pb = b[i];
                if (pa == null || pb == null)
                {
                    if (pa != pb) return false;
                    continue;
                }
                if (pa.MaxFingers != pb.MaxFingers || pa.Clicked != pb.Clicked
                    || !Same(pa.FingerX, pb.FingerX) || !Same(pa.FingerY, pb.FingerY)
                    || !Same(pa.FingerPressure, pb.FingerPressure) || !Same(pa.FingerDown, pb.FingerDown)
                    || !Same(pa.FingerContactId, pb.FingerContactId))
                    return false;
            }
            return true;
        }

        private static bool SameMidi(MidiInputState a, MidiInputState b)
        {
            if (a == null || b == null) return a == b;
            return a.PitchBend == b.PitchBend && Same(a.Notes, b.Notes) && Same(a.Cc, b.Cc)
                && Same(a.CcUp, b.CcUp) && Same(a.CcDown, b.CcDown);
        }

        private static bool SameKeys(AnalogKeyInputState a, AnalogKeyInputState b, ref bool stamps)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count || !Same(a.Codes, b.Codes) || !Same(a.Depths, b.Depths)) return false;
            // The stamps are the device row's own array, which every copy of
            // its state carries: a new array is a new row, not new input.
            if (!ReferenceEquals(a.ReadStamps, b.ReadStamps)) stamps = true;
            return true;
        }

        private static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

        private static bool Same(float[] a, float[] b)
        {
            if (a == null || b == null) return a == b;
            return MemoryMarshal.Cast<float, int>(a.AsSpan()).SequenceEqual(MemoryMarshal.Cast<float, int>(b.AsSpan()));
        }

        private static bool Same(int[] a, int[] b)
        {
            if (a == null || b == null) return a == b;
            return a.AsSpan().SequenceEqual(b);
        }

        private static bool Same(long[] a, long[] b)
        {
            if (a == null || b == null) return a == b;
            return a.AsSpan().SequenceEqual(b);
        }

        private static bool Same(bool[] a, bool[] b)
        {
            if (a == null || b == null) return a == b;
            return a.AsSpan().SequenceEqual(b);
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null) return a == b;
            return a.AsSpan().SequenceEqual(b);
        }
    }
}
