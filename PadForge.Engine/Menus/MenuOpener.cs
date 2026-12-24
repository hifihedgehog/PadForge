namespace PadForge.Engine.Menus
{
    /// <summary>Opens With's press state for one menu on one slot (#603):
    /// the fields the Keyboard menu keeps for its own Opens With
    /// (InputManager.OnScreenKeyboard's OskMenuRecord).</summary>
    public sealed class MenuOpenerState
    {
        /// <summary>The menu has been read once. An input held at that first
        /// read waits for its release.</summary>
        public bool Seen;

        /// <summary>Last poll's press of Opens With.</summary>
        public bool Was;

        /// <summary>This press has acted.</summary>
        public bool Fired;

        /// <summary>Opens With holds the menu open.</summary>
        public bool Open;

        public long DownMs;
        public long LastPressMs = long.MinValue;
        public int Streak;

        public void Reset()
        {
            Seen = false;
            Was = false;
            Fired = false;
            Open = false;
            DownMs = 0;
            LastPressMs = long.MinValue;
            Streak = 0;
        }

        /// <summary>Opens or closes the menu from outside its input: an Open
        /// Menu that names it, or one that opens another menu in its place
        /// (#630). The press state starts over, so an Opens With held now
        /// has had its act. Its release still closes a While Held menu, as
        /// the release of the press that opened it does.</summary>
        public void Set(bool open)
        {
            Reset();
            Open = open;
        }
    }

    /// <summary>
    /// Opens With on a Radial Ring or a Touch Grid (#603): a press of the
    /// menu's own input opens and closes it, and Steer With only moves the
    /// highlight. Each press mode acts by the rule the Keyboard menu's Opens
    /// With follows (InputManager.OnScreenKeyboard.ReadMenuInputs), which is
    /// the macro trigger's (EvaluateHoldForMsTrigger,
    /// EvaluateShortPressTrigger, EvaluateDoublePressTrigger,
    /// EvaluateTriplePressTrigger, EvaluateSinglePressTrigger). While Held
    /// opens on the press and closes on its release. Every other mode opens
    /// on one act and closes on the next.
    /// </summary>
    public static class MenuOpener
    {
        /// <summary>How far past the press window a single press still acts:
        /// the macro trigger's SinglePressStaleGraceMs, the Keyboard menu's
        /// OskSinglePressGraceMs.</summary>
        public const long SinglePressGraceMs = 250;

        /// <summary>Advances one poll and returns whether the menu is open.
        /// <paramref name="held"/> is this poll's press of Opens With,
        /// <paramref name="ms"/> the hold time or press window
        /// (<see cref="KeyboardMenuDefaults.OpenPressMs"/>), and
        /// <paramref name="layerOk"/> the menu's layer gate. A menu outside
        /// its layer is closed and opens only in it.</summary>
        public static bool Step(MenuOpenerState s, KeyboardOpenPress press, int ms, bool held, bool layerOk, long now)
        {
            if (s == null) return false;
            if (!layerOk) s.Open = false;
            if (!s.Seen)
            {
                s.Seen = true;
                s.Fired = held;
                s.Was = held;
                return s.Open;
            }

            bool rose = held && !s.Was, fell = !held && s.Was;
            if (rose)
            {
                s.DownMs = now;
                s.Fired = false;
            }
            bool act = false;
            switch (press)
            {
                case KeyboardOpenPress.Hold:
                    act = held && !s.Fired && now - s.DownMs >= ms;
                    break;
                case KeyboardOpenPress.ShortPress:
                    act = fell && !s.Fired && now - s.DownMs < ms;
                    break;
                case KeyboardOpenPress.Release:
                    act = fell && !s.Fired;
                    break;
                case KeyboardOpenPress.DoublePress:
                    if (rose)
                    {
                        act = s.LastPressMs != long.MinValue && now - s.LastPressMs <= ms;
                        s.LastPressMs = act ? long.MinValue : now;
                    }
                    break;
                case KeyboardOpenPress.TriplePress:
                    if (rose)
                    {
                        bool chained = s.LastPressMs != long.MinValue && now - s.LastPressMs <= ms;
                        s.Streak = chained ? s.Streak + 1 : 1;
                        s.LastPressMs = now;
                        if (s.Streak >= 3)
                        {
                            act = true;
                            s.Streak = 0;
                            s.LastPressMs = long.MinValue;
                        }
                    }
                    break;
                case KeyboardOpenPress.SinglePress:
                    if (rose)
                    {
                        bool chained = s.LastPressMs != long.MinValue && now - s.LastPressMs <= ms;
                        s.Streak = chained ? s.Streak + 1 : 1;
                        s.LastPressMs = now;
                    }
                    else if (s.LastPressMs != long.MinValue && now - s.LastPressMs > ms)
                    {
                        long elapsed = now - s.LastPressMs;
                        if (s.Streak == 1)
                        {
                            s.Streak = 0;
                            s.LastPressMs = long.MinValue;
                            // A window that ended long ago predates a stop:
                            // no ghost press.
                            act = elapsed <= ms + SinglePressGraceMs;
                        }
                        else if (!held)
                        {
                            s.Streak = 0;
                            s.LastPressMs = long.MinValue;
                        }
                    }
                    break;
                case KeyboardOpenPress.WhileHeld:
                    if (rose && layerOk) s.Open = true;
                    else if (fell) s.Open = false;
                    break;
                default:
                    act = rose;
                    break;
            }
            if (act)
            {
                s.Fired = true;
                if (s.Open) s.Open = false;
                else if (layerOk) s.Open = true;
            }
            s.Was = held;
            return s.Open;
        }
    }
}
