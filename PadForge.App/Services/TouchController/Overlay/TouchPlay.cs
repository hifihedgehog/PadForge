using System;
using System.Collections.Generic;
using PadForge.Common.TouchController;
using PadForge.Engine;

namespace PadForge.Services.TouchController
{
    /// <summary>
    /// The Touch Controller's controls in play (#599): which touch holds
    /// which control, what each control sends, and how each is drawn. It
    /// keeps one table of the pointers down on the pad's controls, in the
    /// scene's pixels, for the whole pad, since a pointer stays with the
    /// window it landed in and Slide Between Buttons carries it to a control
    /// of another window. It knows no window: the overlay's thread hands it
    /// each pointer's down, move, up and loss, and every message lands as
    /// one change of the device's state.
    ///
    /// <para>The touch rules follow RetroArch's overlay (input_driver.c,
    /// input_overlay_poll): a hit shape wider than the drawing
    /// (PadScene.HitShapes), a touch that held a control last time tested
    /// against a wider range (its range_mod) so a thumb that drifts keeps
    /// the press, and a D-pad whose diagonals take a share of the circle by
    /// a sensitivity (input_overlay_get_eightway_slope_limits, at its
    /// default of 80). A stick is at full throw at its edge, as RetroArch's
    /// analog area reads its range (input_overlay_get_analog_state). A
    /// D-pad has a still middle, GlassPad's 12 of its 90 (DpadZone.UpdateHat).
    /// A slide trigger pulls as far as the thumb travels up from where it
    /// landed, all the way at the trigger's height. A touch area's fingers take the lowest
    /// free of five slots, and a second tap within 300 ms clicks it, as the
    /// Touchpad Overlay does.</para>
    ///
    /// <para>One thread only: the overlay's.</para>
    /// </summary>
    internal sealed class TouchPlay
    {
        /// <summary>How much further than its hit shape, in units, a held
        /// press keeps its touch: RetroArch's range_mod for a thumb that
        /// cannot feel the edge it drifts over.</summary>
        internal const double HoldReachUnits = 6;

        /// <summary>A D-pad's still middle, as a share of its half side: a
        /// thumb resting on its middle pushes no way. GlassPad's 12 of its
        /// 90 (DpadZone.UpdateHat); PPSSPP's PSPDpad keeps a tenth.</summary>
        internal const double DpadStillShare = 12.0 / 90;

        /// <summary>The D-pad's diagonals against its four ways: RetroArch's
        /// default dpad diagonal sensitivity, where 100 makes them alike.</summary>
        internal const int DpadDiagonalSensitivity = 80;

        /// <summary>A touch area's double tap, as the Touchpad Overlay
        /// reads one (its DoubleTapMs).</summary>
        internal const int DoubleTapMs = 300;

        /// <summary>A tap is a touch that lifts this soon, within
        /// <see cref="TapSlopUnits"/> of where it landed.</summary>
        internal const int TapMs = 250;
        internal const double TapSlopUnits = 3;

        /// <summary>How long a double tap holds the touch area's click.
        /// Longer than one engine pass at every polling level.</summary>
        internal const int ClickPulseMs = 50;

        /// <summary>The pointers followed at once. Windows' touch screens
        /// report ten; a pointer beyond this is left alone.</summary>
        internal const int MaxContacts = 32;

        private sealed class Contact
        {
            internal uint Id;
            internal int Control = -1;
            internal int Finger = -1;
            internal double X, Y, DownX, DownY;
            internal long DownMs;
            internal double Moved;
            internal double BaseX, BaseY;
            internal long Engaged;
        }

        private readonly TouchControllerDevice _device;
        private readonly List<Contact> _contacts = new();
        private PadScene _scene;
        private PadHitShape[] _holdShapes = Array.Empty<PadHitShape>();
        private int[] _holders = Array.Empty<int>();
        private Contact[] _owners = Array.Empty<Contact>();
        private readonly Contact[] _fingers = new Contact[TouchControllerDevice.MaxFingers];
        private long _sequence;
        private long _clickUntil = long.MinValue;
        private long _lastTapMs = long.MinValue;
        private int _lastTapArea = -1;
        private double _lowSlope, _highSlope;

        internal TouchPlay(TouchControllerDevice device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            SlopesOf(DpadDiagonalSensitivity, out _lowSlope, out _highSlope);
        }

        /// <summary>Whether a touch that holds a button and slides onto
        /// another lets the first go and presses the second.</summary>
        internal bool SlideBetweenButtons { get; set; } = true;

        /// <summary>The device the touches write.</summary>
        internal TouchControllerDevice Device => _device;

        /// <summary>The controls whose look changed since the overlay last
        /// drew them or cleared the list, with the look each had before, in
        /// the order they changed. A control is listed once.</summary>
        internal readonly List<(int Control, PadControlLook Before)> Changes = new();

        /// <summary>When a touch last landed, moved or lifted, on the
        /// clock the calls carry. Fade When Idle counts from here.</summary>
        internal long LastTouchMs { get; private set; } = long.MinValue;

        /// <summary>The pointers down on the pad now.</summary>
        internal int ContactCount => _contacts.Count;

        /// <summary>The next time <see cref="Tick"/> has work, or
        /// long.MaxValue.</summary>
        internal long NextDeadline => _clickUntil != long.MinValue ? _clickUntil : long.MaxValue;

        /// <summary>Plays a new scene: every touch let go and every control
        /// at rest, the device's own release left to the caller.</summary>
        internal void Begin(PadScene scene)
        {
            Clear();
            _scene = scene;
            int n = scene?.Count ?? 0;
            _holders = new int[n];
            _owners = new Contact[n];
            _holdShapes = new PadHitShape[n];
            for (int i = 0; i < n; i++) _holdShapes[i] = HoldShapeOf(scene, i);
            Changes.Clear();
        }

        /// <summary>Plays a scene of the same pad placed the same way, with a
        /// new look or new labels: every touch kept, every control drawn as
        /// it was. False, and nothing changed, when its controls sit
        /// elsewhere; the caller then begins it afresh.</summary>
        internal bool Carry(PadScene scene)
        {
            if (_scene == null || scene == null || scene.Count != _scene.Count) return false;
            for (int i = 0; i < scene.Count; i++)
                if (scene.Rect(i) != _scene.Rect(i) || scene.Control(i).Kind != _scene.Control(i).Kind) return false;
            for (int i = 0; i < scene.Count; i++) scene.Looks[i] = _scene.Looks[i];
            _scene = scene;
            for (int i = 0; i < scene.Count; i++) _holdShapes[i] = HoldShapeOf(scene, i);
            return true;
        }

        /// <summary>Every touch dropped and every control drawn at rest. A
        /// finger still down needs a new press. The device is not written:
        /// the caller lets it go (TouchControllerDevice.ReleaseAll) once
        /// nothing writes for the old touches.</summary>
        internal void Clear()
        {
            _contacts.Clear();
            Array.Clear(_holders);
            Array.Clear(_owners);
            Array.Clear(_fingers);
            _clickUntil = long.MinValue;
            _lastTapMs = long.MinValue;
            _lastTapArea = -1;
            if (_scene == null) return;
            for (int i = 0; i < _scene.Count; i++) SetLook(i, PadControlLook.Rest);
        }

        // ── Pointer events, each one change of the device ──

        /// <summary>A pointer landed at (x, y), in the scene's pixels.
        /// Returns whether it pressed a control, for Press Sound and Press
        /// Rumble.</summary>
        internal bool Down(uint id, double x, double y, long nowMs)
        {
            if (_scene == null) return false;
            LastTouchMs = nowMs;
            if (Find(id) is { } stale) Release(stale);
            if (_contacts.Count >= MaxContacts) return false;
            var c = new Contact { Id = id, X = x, Y = y, DownX = x, DownY = y, DownMs = nowMs };
            _contacts.Add(c);
            bool pressed = Engage(c, _scene.ControlAt(x, y));
            Publish();
            return pressed;
        }

        /// <summary>A pointer down moved to (x, y). Returns whether it
        /// pressed another control (Slide Between Buttons).</summary>
        internal bool Move(uint id, double x, double y, long nowMs)
        {
            var c = Find(id);
            if (c == null) return false;
            LastTouchMs = nowMs;
            c.X = x;
            c.Y = y;
            c.Moved = Math.Max(c.Moved, Math.Sqrt((x - c.DownX) * (x - c.DownX) + (y - c.DownY) * (y - c.DownY)));
            bool pressed = false;
            int i = c.Control;
            if (i >= 0)
            {
                var w = _scene.Control(i);
                int other = SlideBetweenButtons && IsPressLike(w) ? _scene.ControlAt(x, y) : -1;
                if (other >= 0 && other != i && IsPressLike(_scene.Control(other)))
                {
                    Disengage(c);
                    pressed = Engage(c, other);
                }
                else if ((IsPressLike(w) || w.Kind == TouchControllerControlKinds.Dpad) && !_holdShapes[i].Contains(x, y))
                {
                    // Past the range a held press keeps: the control is let
                    // go, and the touch takes no control until it lifts,
                    // unless it slides onto a button.
                    Disengage(c);
                }
                else Follow(c);
            }
            else if (SlideBetweenButtons)
            {
                int other = _scene.ControlAt(x, y);
                if (other >= 0 && IsPressLike(_scene.Control(other))) pressed = Engage(c, other);
            }
            Publish();
            return pressed;
        }

        /// <summary>A pointer lifted. A short touch on a touch area that
        /// follows another within <see cref="DoubleTapMs"/> clicks it.</summary>
        internal void Up(uint id, long nowMs)
        {
            var c = Find(id);
            if (c == null) return;
            LastTouchMs = nowMs;
            int area = c.Finger >= 0 ? c.Control : -1;
            bool tap = area >= 0 && nowMs - c.DownMs <= TapMs && c.Moved <= TapSlopUnits * Scale;
            Release(c);
            if (tap)
            {
                if (_lastTapArea == area && nowMs - _lastTapMs <= DoubleTapMs)
                {
                    _clickUntil = nowMs + ClickPulseMs;
                    _lastTapMs = long.MinValue;
                    _lastTapArea = -1;
                    UpdateLook(area);
                }
                else
                {
                    _lastTapMs = nowMs;
                    _lastTapArea = area;
                }
            }
            Publish();
        }

        /// <summary>A pointer gone without an up: canceled, its capture lost,
        /// or found to be a palm. What it held is let go and nothing is
        /// tapped.</summary>
        internal void Lose(uint id)
        {
            var c = Find(id);
            if (c == null) return;
            Release(c);
            Publish();
        }

        /// <summary>Ends a touch area's click pulse when its time is up.</summary>
        internal void Tick(long nowMs)
        {
            if (_clickUntil == long.MinValue || nowMs < _clickUntil) return;
            _clickUntil = long.MinValue;
            if (_scene != null)
                for (int i = 0; i < _scene.Count; i++)
                    if (_scene.Control(i).Kind == TouchControllerControlKinds.Touch) UpdateLook(i);
            Publish();
        }

        // ── Holding and letting go ──

        private double Scale => _scene?.Placement.Scale ?? 1;

        private static bool IsPressLike(TouchControllerControl w)
            => w.Kind == TouchControllerControlKinds.Button || w.IsPressTrigger;

        private Contact Find(uint id)
        {
            foreach (var c in _contacts) if (c.Id == id) return c;
            return null;
        }

        private void Release(Contact c)
        {
            Disengage(c);
            _contacts.Remove(c);
        }

        private bool Engage(Contact c, int i)
        {
            if (i < 0 || i >= _scene.Count) return false;
            var w = _scene.Control(i);
            if (IsPressLike(w))
            {
                _holders[i]++;
            }
            else if (w.Kind == TouchControllerControlKinds.Touch)
            {
                int f = Array.IndexOf(_fingers, null);
                if (f < 0) return false;
                _fingers[f] = c;
                c.Finger = f;
            }
            else
            {
                // A stick, a D-pad or a slide trigger follows one thumb.
                if (_owners[i] != null) return false;
                _owners[i] = c;
                if (w.Kind == TouchControllerControlKinds.Stick)
                {
                    var r = _scene.Rect(i);
                    var at = PadRenderer.StickParts(r, w.IsFloatingStick, PadControlLook.Rest);
                    double bx = at.Base.X, by = at.Base.Y;
                    if (w.IsFloatingStick)
                    {
                        // The base lands under the thumb, kept inside its
                        // zone as the drawing keeps it.
                        var landed = PadControlLook.Rest;
                        landed.BaseShown = true;
                        landed.BaseX = c.X - r.X;
                        landed.BaseY = c.Y - r.Y;
                        var parts = PadRenderer.StickParts(r, true, landed);
                        bx = parts.Base.X;
                        by = parts.Base.Y;
                    }
                    c.BaseX = bx;
                    c.BaseY = by;
                }
            }
            c.Control = i;
            c.Engaged = ++_sequence;
            UpdateLook(i);
            return true;
        }

        private void Disengage(Contact c)
        {
            int i = c.Control;
            if (i < 0) return;
            var w = _scene.Control(i);
            if (IsPressLike(w)) _holders[i] = Math.Max(0, _holders[i] - 1);
            else if (w.Kind == TouchControllerControlKinds.Touch)
            {
                if (c.Finger >= 0 && ReferenceEquals(_fingers[c.Finger], c)) _fingers[c.Finger] = null;
                c.Finger = -1;
            }
            else if (ReferenceEquals(_owners[i], c)) _owners[i] = null;
            c.Control = -1;
            UpdateLook(i);
        }

        private void Follow(Contact c)
        {
            if (c.Control >= 0) UpdateLook(c.Control);
        }

        // ── What each control reads ──

        /// <summary>A stick's throw from its middle (fixed) or from where
        /// its base landed (floating), -1 to 1 along and down, kept inside
        /// the unit circle.</summary>
        private (double X, double Y) StickThrow(int i, Contact c)
        {
            var w = _scene.Control(i);
            var r = _scene.Rect(i);
            double side = Math.Min(r.W, r.H);
            double reach = (w.IsFloatingStick ? side * PadRenderer.BaseShare : side) / 2;
            if (!(reach > 0)) return (0, 0);
            double nx = (c.X - c.BaseX) / reach, ny = (c.Y - c.BaseY) / reach;
            double mag = Math.Sqrt(nx * nx + ny * ny);
            if (mag > 1) { nx /= mag; ny /= mag; }
            return (nx, ny);
        }

        /// <summary>The D-pad's way under the thumb, 0 to 7 clockwise from
        /// up, or -1 in its still middle.</summary>
        private int DpadWay(int i, Contact c)
        {
            var r = _scene.Rect(i);
            double half = Math.Min(r.W, r.H) / 2;
            if (!(half > 0)) return -1;
            double dx = (c.X - (r.X + r.W / 2)) / half, dy = (c.Y - (r.Y + r.H / 2)) / half;
            return WayOf(dx, dy, _scene.Control(i).IsFourWayDpad, _lowSlope, _highSlope);
        }

        /// <summary>The way a push of (dx, dy) of the half side points: none
        /// inside the still middle, the four ways alone on a four-way pad,
        /// and on an eight-way pad a diagonal between the two slopes
        /// (input_overlay_get_eightway_state).</summary>
        internal static int WayOf(double dx, double dy, bool fourWay, double lowSlope, double highSlope)
        {
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || dx * dx + dy * dy < DpadStillShare * DpadStillShare) return -1;
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            if (fourWay) return ay >= ax ? (dy < 0 ? 0 : 4) : (dx > 0 ? 2 : 6);
            bool vertical = ay > highSlope * ax, horizontal = ay < lowSlope * ax;
            if (dx > 0)
            {
                if (dy < 0) return vertical ? 0 : horizontal ? 2 : 1;
                return vertical ? 4 : horizontal ? 2 : 3;
            }
            if (dy < 0) return vertical ? 0 : horizontal ? 6 : 7;
            return vertical ? 4 : horizontal ? 6 : 5;
        }

        /// <summary>RetroArch's slope limits for a diagonal sensitivity:
        /// the diagonals' share of a quarter turn, between 22.5 and 67.5
        /// degrees at most.</summary>
        internal static void SlopesOf(int sensitivity, out double low, out double high)
        {
            double f = 2.0 * sensitivity / (100.0 + sensitivity);
            high = Math.Tan(f * (0.375 * Math.PI) + (1 - f) * (0.25 * Math.PI));
            low = Math.Tan(f * (0.125 * Math.PI) + (1 - f) * (0.25 * Math.PI));
        }

        /// <summary>A slide trigger's pull: how far the thumb has traveled
        /// up from where it landed, as a share of the trigger's height. The
        /// landing pulls nothing, so a thumb that lands anywhere on it
        /// starts at rest.</summary>
        private double PullOf(int i, Contact c)
        {
            var r = _scene.Rect(i);
            if (!(r.H > 0)) return 0;
            return Math.Clamp((c.DownY - c.Y) / r.H, 0, 1);
        }

        private (double X, double Y) ShareOn(int i, Contact c)
        {
            var r = _scene.Rect(i);
            return (r.W > 0 ? Math.Clamp((c.X - r.X) / r.W, 0, 1) : 0, r.H > 0 ? Math.Clamp((c.Y - r.Y) / r.H, 0, 1) : 0);
        }

        private bool Clicking => _clickUntil != long.MinValue;

        // ── Looks ──

        private void UpdateLook(int i)
        {
            var w = _scene.Control(i);
            var look = PadControlLook.Rest;
            if (IsPressLike(w))
            {
                look.Pressed = _holders[i] > 0;
                if (w.Kind == TouchControllerControlKinds.Slider) look.Pull = look.Pressed ? 1 : 0;
            }
            else if (w.Kind == TouchControllerControlKinds.Touch)
            {
                int n = 0;
                foreach (var f in _fingers) if (f != null && f.Control == i) n++;
                if (n > 0)
                {
                    var dots = new (double X, double Y)[n];
                    int k = 0;
                    foreach (var f in _fingers) if (f != null && f.Control == i) dots[k++] = ShareOn(i, f);
                    look.Fingers = dots;
                }
                look.Pressed = n > 0 || Clicking;
            }
            else if (_owners[i] is { } c)
            {
                look.Pressed = true;
                switch (w.Kind)
                {
                    case TouchControllerControlKinds.Stick:
                        var (nx, ny) = StickThrow(i, c);
                        look.KnobX = nx;
                        look.KnobY = ny;
                        if (w.IsFloatingStick)
                        {
                            var r = _scene.Rect(i);
                            look.BaseShown = true;
                            look.BaseX = c.BaseX - r.X;
                            look.BaseY = c.BaseY - r.Y;
                        }
                        break;
                    case TouchControllerControlKinds.Dpad:
                        look.DpadWay = DpadWay(i, c);
                        break;
                    case TouchControllerControlKinds.Slider:
                        look.Pull = PullOf(i, c);
                        break;
                }
            }
            SetLook(i, look);
        }

        private void SetLook(int i, PadControlLook look)
        {
            var before = _scene.Looks[i];
            if (SameLook(before, look)) return;
            bool listed = false;
            foreach (var (control, _) in Changes) if (control == i) { listed = true; break; }
            if (!listed) Changes.Add((i, before));
            _scene.Looks[i] = look;
        }

        internal static bool SameLook(PadControlLook a, PadControlLook b)
        {
            if (a.Pressed != b.Pressed || a.KnobX != b.KnobX || a.KnobY != b.KnobY || a.BaseShown != b.BaseShown
                || a.BaseX != b.BaseX || a.BaseY != b.BaseY || a.DpadWay != b.DpadWay || a.Pull != b.Pull || a.Selected != b.Selected)
                return false;
            var fa = a.Fingers;
            var fb = b.Fingers;
            if (ReferenceEquals(fa, fb)) return true;
            if (fa == null || fb == null || fa.Length != fb.Length) return false;
            for (int k = 0; k < fa.Length; k++) if (fa[k] != fb[k]) return false;
            return true;
        }

        // ── The device ──

        /// <summary>Writes every control's value in one change: a button
        /// down while any touch holds a control of its slot, an axis from
        /// the stick or trigger that holds it (the stick's when both do),
        /// the hat from the D-pad held last, and the fingers and the click
        /// of the touch areas. A value already set publishes nothing.</summary>
        private void Publish() => _device.Edit(this, static (e, play) => play.WriteInto(e));

        private void WriteInto(TouchControllerEdit e)
        {
            var scene = _scene;
            if (scene == null) return;
            int hat = -1;
            long hatAt = -1;
            bool dpad = false, touch = false;
            for (int i = 0; i < scene.Count; i++)
            {
                var w = scene.Control(i);
                switch (w.Kind)
                {
                    case TouchControllerControlKinds.Button:
                        e.SetButton(w.Code, ButtonHeld(w.Code));
                        break;
                    case TouchControllerControlKinds.Slider:
                        e.SetAxis(w.Code, AxisValue(w.Code));
                        break;
                    case TouchControllerControlKinds.Stick:
                        e.SetAxis(w.Code, AxisValue(w.Code));
                        e.SetAxis(w.Code + 1, AxisValue(w.Code + 1));
                        break;
                    case TouchControllerControlKinds.Dpad:
                        dpad = true;
                        if (_owners[i] is { } d && d.Engaged > hatAt)
                        {
                            int way = scene.Looks[i].DpadWay;
                            if (way >= 0) { hat = way * 4500; hatAt = d.Engaged; }
                        }
                        break;
                    case TouchControllerControlKinds.Touch:
                        touch = true;
                        break;
                }
            }
            if (dpad) e.SetHat(hat);
            if (touch)
            {
                for (int f = 0; f < _fingers.Length; f++)
                {
                    var c = _fingers[f];
                    if (c != null && c.Control >= 0)
                    {
                        var (x, y) = ShareOn(c.Control, c);
                        e.SetFinger(f, (float)x, (float)y, true);
                    }
                    else e.SetFinger(f, 0, 0, false);
                }
                e.SetTouchpadClick(Clicking);
            }
        }

        private bool ButtonHeld(int code)
        {
            for (int i = 0; i < _scene.Count; i++)
            {
                var w = _scene.Control(i);
                if (w.Kind == TouchControllerControlKinds.Button && w.Code == code && _holders[i] > 0) return true;
            }
            return false;
        }

        /// <summary>An axis's value: the throw of the stick that holds it
        /// (the one held last when two do), else the pull of the triggers
        /// that hold it, else its rest (TouchControllerSurface.RestOf: the
        /// middle for a stick's axis, 0 for a trigger's).</summary>
        private int AxisValue(int axis)
        {
            Contact best = null;
            int bestControl = -1, bestPart = 0;
            double pull = -1;
            for (int i = 0; i < _scene.Count; i++)
            {
                var w = _scene.Control(i);
                if (w.Kind == TouchControllerControlKinds.Stick && (axis == w.Code || axis == w.Code + 1) && _owners[i] is { } c)
                {
                    if (best == null || c.Engaged > best.Engaged) { best = c; bestControl = i; bestPart = axis - w.Code; }
                }
                else if (w.Kind == TouchControllerControlKinds.Slider && w.Code == axis)
                {
                    if (w.IsPressTrigger) { if (_holders[i] > 0) pull = Math.Max(pull, 1); }
                    else if (_owners[i] != null) pull = Math.Max(pull, _scene.Looks[i].Pull);
                }
            }
            if (best != null)
            {
                var look = _scene.Looks[bestControl];
                double n = bestPart == 0 ? look.KnobX : look.KnobY;
                return (int)Math.Round((Math.Clamp(n, -1, 1) * 0.5 + 0.5) * 65535);
            }
            if (pull >= 0) return (int)Math.Round(Math.Clamp(pull, 0, 1) * 65535);
            return _device.Surface.RestOf(axis);
        }

        // ── Shapes ──

        /// <summary>The range a held press keeps its touch in: the control's
        /// hit shape grown by <see cref="HoldReachUnits"/>.</summary>
        private static PadHitShape HoldShapeOf(PadScene scene, int i)
        {
            var hit = scene.HitShapes[i];
            double m = HoldReachUnits * scene.Placement.Scale;
            var b = hit.Bounds;
            return new PadHitShape(hit.Kind, new PadRect(b.X - m, b.Y - m, b.W + 2 * m, b.H + 2 * m),
                hit.Kind == PadHitKind.RoundRect ? hit.Radius + m : 0);
        }
    }
}
