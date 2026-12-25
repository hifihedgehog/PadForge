using System;
using PadForge.Engine.Data;

namespace PadForge.Engine.Common.Mapping
{
    /// <summary>What a row makes of its sources.</summary>
    public enum RowRead
    {
        /// <summary>A press: a button, a D-pad direction, a key, a
        /// note.</summary>
        Press,

        /// <summary>A value on a two-way axis: a stick, the mouse, a CC, a
        /// touchpad row, Motion Pitch, Yaw and Roll.</summary>
        Axis,

        /// <summary>A pull from rest: a trigger, a grip, a button's
        /// pressure.</summary>
        Pull,
    }

    /// <summary>Which of a source's settings the row it stands on reads, for
    /// the page, which offers no other. The answers are those of
    /// <see cref="SourceCoercion"/>'s button, axis and trigger reads and of
    /// the finger's mouse lane, so a read that takes a setting in or lets one
    /// go changes its answer here (SourceSwitchesTests holds the two
    /// together). A mode that reads keys of its own reads none.</summary>
    public static class SourceSwitches
    {
        /// <summary>Half: a stick, a trigger, a mouse's motion and travel, a
        /// lean and a tilt. A gyro's turn has a direction to pick for a press
        /// alone. A slider has no middle, and only a Motion Pitch, Yaw or
        /// Roll row asks for its Half, which keeps it from being read one
        /// way. Motion Lean takes it as a press and a pull, and the pointer's
        /// place on an axis, while it steers by settings of its own. A finger's
        /// place and its pressure are read whole. A source with no input yet
        /// answers as a stick does.</summary>
        public static bool ReadsHalf(MappingSource src, RowRead read, string target)
        {
            if (!SourceEvaluator.IsDescriptorKind(src.Kind)) return false;
            string s = SourceCoercion.CanonicalDescriptor(src.Descriptor);
            if (s.Length == 0 || IsAxis(s) || SourceEvaluator.IsMouseTravel(src)
                || SourceCoercion.IsGravityTiltFamilyDescriptor(s)
                || s.StartsWith("Mouse Motion ", StringComparison.Ordinal))
                return true;
            if (IsTurn(s)) return read == RowRead.Press;
            if (IsSlider(s)) return MappingSetMigrator.IsMotionAxisTarget(target);
            if (SourceCoercion.IsMouseCursorDescriptor(s)) return read == RowRead.Axis;
            return read != RowRead.Axis
                && (SourceCoercion.IsMotionLeanDescriptor(s) || SourceCoercion.IsMotionLeanAuxDescriptor(s));
        }

        /// <summary>Bidirectional, which reads both halves again: wherever Half
        /// is on and read, but on a slider, which has one side.</summary>
        public static bool ReadsBidirectional(MappingSource src, RowRead read, string target)
            => src.HalfAxis && ReadsHalf(src, read, target)
            && (SourceEvaluator.IsMouseTravel(src) || !IsSlider(SourceCoercion.CanonicalDescriptor(src.Descriptor)));

        /// <summary>Flip Output: Half took Invert, and the row is an axis
        /// with a side to turn to.</summary>
        public static bool ReadsInvertOutput(MappingSource src, RowRead read, string target)
            => SourceEvaluator.IsDescriptorKind(src.Kind) && read == RowRead.Axis
            && SourceCoercion.InvertConsumedByHalfAxisRead(src);

        /// <summary>Acceleration: a stick, a trigger, a slider and a gyro's
        /// turn. The scroll rows count a finger's travel and take it too, the
        /// pointer rows count it on a lane that takes the pad's own, and the
        /// others read the finger's place.</summary>
        public static bool ReadsAcceleration(MappingSource src, RowRead read, string target)
        {
            if (!SourceEvaluator.IsDescriptorKind(src.Kind) || SourceEvaluator.IsMouseTravel(src)) return false;
            string s = SourceCoercion.CanonicalDescriptor(src.Descriptor);
            if (IsFingerPlace(s)) return target is "KbmScroll" or "KbmScrollH";
            return ReadsStrength(src, read, s) && (IsAxis(s) || IsSlider(s) || IsTurn(s));
        }

        /// <summary>Response Curve, Outer Range and Anti-Deadzone: the inputs
        /// Acceleration names, a finger's place wherever no pointer row counts
        /// its travel, a finger gesture's axis, and a held position read whole
        /// on an axis.</summary>
        public static bool ReadsCurve(MappingSource src, RowRead read, string target)
        {
            if (!SourceEvaluator.IsDescriptorKind(src.Kind)) return false;
            string s = SourceCoercion.CanonicalDescriptor(src.Descriptor);
            if (IsPosition(src, s)) return read == RowRead.Axis && !src.HalfAxis;
            if (IsFingerPlace(s)) return read != RowRead.Press && target is not ("KbmMouseX" or "KbmMouseY");
            return ReadsStrength(src, read, s)
                && (IsAxis(s) || IsSlider(s) || IsTurn(s)
                    || (SourceCoercion.TryParseTouchpadGesture(s, out _, out string gesture)
                        && SourceCoercion.IsTouchpadGestureAxis(gesture)));
        }

        /// <summary>Deadzone Shape and Inner Deadzone: a stick or trigger, or
        /// a mouse's position, read whole.</summary>
        public static bool ReadsDeadZoneShape(MappingSource src, RowRead read, string target)
        {
            if (src.HalfAxis || !ReadsCurve(src, read, target)) return false;
            string s = SourceCoercion.CanonicalDescriptor(src.Descriptor);
            return IsAxis(s) || (IsPosition(src, s) && !SourceCoercion.IsGravityTiltFamilyDescriptor(s));
        }

        /// <summary>How far or how fast the input is counts on the row. A
        /// press asks only whether it is past the deadzone, except in Rapid
        /// Trigger, which follows the depth.</summary>
        private static bool ReadsStrength(MappingSource src, RowRead read, string s)
            => read != RowRead.Press
            || (SourceEvaluator.IsRapidTriggerKind(src) && SourceCoercion.IsRapidTriggerSource(s));

        /// <summary>A gyro's rate, and not the lean and tilt that share its
        /// prefix.</summary>
        private static bool IsTurn(string s)
            => SourceCoercion.IsGyroDescriptor(s) && !SourceCoercion.IsGravityTiltFamilyDescriptor(s)
            && s != SourceCoercion.GyroEngagedDescriptor;

        /// <summary>A held position: the travel family, a lean, a tilt, and
        /// the pointer's place, which takes the shaping while it steers by
        /// settings of its own.</summary>
        private static bool IsPosition(MappingSource src, string s)
            => SourceEvaluator.IsMouseTravel(src) || SourceCoercion.IsGravityTiltFamilyDescriptor(s)
            || SourceCoercion.IsMouseCursorDescriptor(s);

        private static bool IsFingerPlace(string s) => SourceCoercion.IsTouchpadFingerAxisDescriptor(s);

        private static bool IsAxis(string s) => s.StartsWith("Axis ", StringComparison.Ordinal);

        private static bool IsSlider(string s) => s.StartsWith("Slider ", StringComparison.Ordinal);
    }
}
