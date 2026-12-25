using System;
using System.Collections.Generic;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PadForge.Common.Input
{
    /// <summary>
    /// The combination a recorder keeps while buttons are held and let go:
    /// what was held together, until another input joins it. Letting the
    /// buttons go one after another takes none out, and the first press after
    /// the last one is up starts a new combination.
    /// </summary>
    internal sealed class RecordedCombo<T>
    {
        private readonly Func<T, T, bool> _isPartOf;
        private List<T> _kept = new();
        private bool _allUp = true;

        /// <param name="isPartOf">Whether an input held now is a given
        /// recorded one, or a part of it.</param>
        public RecordedCombo(Func<T, T, bool> isPartOf) => _isPartOf = isPartOf;

        /// <summary>Takes what is held now and returns the
        /// combination.</summary>
        public List<T> Look(List<T> held)
        {
            if (held.Count > 0 && (_allUp || !held.TrueForAll(h => _kept.Exists(k => _isPartOf(h, k))))) _kept = held;
            _allUp = held.Count == 0;
            return _kept;
        }
    }

    internal static class RecordedClick
    {
        /// <summary>Whether the pointer is on a button of the row that is
        /// recording, such as Stop. A connected mouse is an input device too,
        /// and a click there is none of the inputs to record.</summary>
        internal static Func<object, bool> IsOnAButtonOf = row =>
        {
            for (var at = Mouse.DirectlyOver as Visual; at != null; at = VisualTreeHelper.GetParent(at) as Visual)
                if (at is ButtonBase button) return ReferenceEquals(button.DataContext, row);
            return false;
        };
    }

    internal static class RecordedHat
    {
        /// <summary>Whether a hat's direction is the recorded one or, where
        /// that is a diagonal, one of its two halves, which is what is left as
        /// the thumb rolls off it. In centidegrees.</summary>
        internal static bool IsPartOf(int held, int recorded)
        {
            int apart = Math.Abs(held - recorded) % 36000;
            if (apart > 18000) apart = 36000 - apart;
            return apart <= 2250 || (recorded % 9000 is > 2250 and < 6750 && apart <= 6750);
        }
    }
}
