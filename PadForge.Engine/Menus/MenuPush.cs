using System;

namespace PadForge.Engine.Menus
{
    /// <summary>One push on a menu's Steer With (#630), followed from its
    /// start until it is let go: a stick past the Engage Deadzone, a finger on
    /// a touchpad, a direction of the D-pad or a face button. A push belongs
    /// to one menu until then, so the one that opened a menu, or closed it,
    /// counts in no other.</summary>
    public struct MenuPush
    {
        /// <summary>A stick is let go under this share of the deadzone its
        /// push counts from, as Opens With's inputs are under 70 percent of
        /// their press point.</summary>
        public const double LetGoShare = 0.7;

        /// <summary>A stick that comes to rest short of that, as a worn one
        /// does, is let go after this long under the deadzone.</summary>
        public const int RestMs = 150;

        /// <summary>A stick that rests past the deadzone never comes back
        /// under it. Once it has fallen by this share of its travel, a rise by
        /// as much is a new push, the way Rapid Trigger presses again.</summary>
        public const double AgainShare = 0.25;

        private double _deadzone, _peak, _low;
        private long _restSinceMs;

        /// <summary>A push counted and is not let go.</summary>
        public bool On;

        /// <summary>The push that is on steers this menu, or did until the
        /// menu closed on it.</summary>
        public bool Taken;

        /// <summary>Follows the push for one poll and returns whether one
        /// starts now. <paramref name="past"/> says it counts.
        /// <paramref name="travel"/> is how far the stick is pushed, 0 to 1,
        /// and <paramref name="deadzone"/> how far it has to be. A surface
        /// that is touched or not gives 1 or 0 and 1. A push that came along
        /// from another menu is judged by the lower of the two
        /// deadzones.</summary>
        public bool Step(bool past, double travel, double deadzone, long nowMs)
        {
            // A low In-Menu Sensitivity asks for more than a full push, which
            // only a corner of the stick's square gives.
            (travel, deadzone) = (Math.Min(travel, 1), Math.Min(deadzone, 1));
            if (On)
            {
                double from = Math.Min(_deadzone, deadzone);
                if (travel >= from) _restSinceMs = 0;
                else if (_restSinceMs == 0) _restSinceMs = nowMs;
                if (travel > _peak) _peak = _low = travel;
                else if (travel < _low) _low = travel;
                bool over = travel < from * LetGoShare
                    || (_restSinceMs != 0 && nowMs - _restSinceMs >= RestMs)
                    || (_peak - _low >= AgainShare && travel - _low >= AgainShare);
                if (!over) return false;
                On = Taken = false;
            }
            if (!past) return false;
            On = true;
            _deadzone = deadzone;
            _peak = _low = travel;
            _restSinceMs = 0;
            return true;
        }
    }
}
