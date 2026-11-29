using System;
using System.Collections.Generic;
using PadForge.Common.TouchController;

namespace PadForge.Services.TouchController
{
    /// <summary>What a pointer held on the Arrange surface is doing.</summary>
    internal enum ArrangeDrag
    {
        None,
        /// <summary>Moving a control.</summary>
        Move,
        /// <summary>Sizing a control by its round handle.</summary>
        Resize,
        /// <summary>Moving the grip.</summary>
        Grip,
    }

    /// <summary>The line the Arrange panel shows, when it shows one.</summary>
    internal enum ArrangeNotice
    {
        None,
        /// <summary>The pad is only fitted to this screen from the
        /// arrangement made for the other way of holding it.</summary>
        Fitted,
        /// <summary>Done with no control on the pad.</summary>
        NeedsControl,
        /// <summary>The pad holds as many controls as the store keeps.</summary>
        Full,
        /// <summary>The store did not take the pad.</summary>
        NotSaved,
    }

    /// <summary>
    /// One Arrange of one pad on one screen (#599), on the screen the pad is
    /// played on, in that screen's pixels, as the emulators' editors work on
    /// the real screen (PPSSPP's TouchControlLayoutScreen, Eden's
    /// InputOverlay, GlassPad's LayoutEditor). A tap picks a control and
    /// leaves it, and the pad, as they are. A drag moves it, its round handle
    /// sizes it, Grid snaps both, a stick and a D-pad stay square, and a
    /// button drawn nearly round becomes round. The first edit on a screen
    /// makes the pad as it is drawn there that screen's own arrangement
    /// (PadPlacement.Adopt), and sizes are kept against the screen's shorter
    /// side. The grip moves as a control does and cannot be removed.
    ///
    /// <para>Pointers come in the screen's pixels from the surface, any
    /// number of them, mouse and touch alike: the first one down works and
    /// the rest wait until it lifts, as Eden's editor moves one control at a
    /// time. No thread but the surface's calls it.</para>
    /// </summary>
    internal sealed class TouchControllerArrangeSession
    {
        /// <summary>The most controls a pad holds: the pad store's limit,
        /// which refuses a pad with more.</summary>
        public const int MostControls = TouchControllerPadRules.MaxControls;

        /// <summary>The longest label a control keeps: the pad store's
        /// limit, which cuts a longer one.</summary>
        public const int LabelMost = TouchControllerPadRules.MaxLabelLength;

        /// <summary>The longest name a pad keeps: the pad store's limit,
        /// which cuts a longer one.</summary>
        public const int NameMost = TouchControllerPadRules.MaxNameLength;

        /// <summary>Windows' drag distance before the surface reads the
        /// display's (SM_CXDRAG and SM_CYDRAG at 96 DPI).</summary>
        public const double MouseDragDefault = 4;

        /// <summary>A finger that travels less than this many pixels is a
        /// tap. A fingertip rolls further than a mouse slips, and a pick that
        /// moved its control by a few pixels would make the arrangement
        /// change under a tap. Eden's editor counts a move from 20 pixels
        /// (InputOverlay.kt moveThreshold).</summary>
        public const double TouchSlop = 20;

        /// <summary>The least side a control is sized to, in pixels, beside
        /// <see cref="PadPlacement.Smallest"/> units: GlassPad's editor keeps
        /// a control at 44 or more (LayoutEditor.cs OnMove), a size a finger
        /// can still find on a small screen.</summary>
        public const double LeastSidePixels = 44;

        /// <summary>The least reach of a handle for a finger, in pixels.</summary>
        public const double HandleLeastReach = 12;

        private const int NoPointer = int.MinValue;

        private readonly string _firstName;
        private readonly string _newStickMode;
        private readonly int _newDpadWays;

        private PadPlacementResult _shown;
        private int _picked = -1;
        private bool _grid = true;
        private string _name;
        private ArrangeNotice _notice;

        // The drag in hand: the pointer, what it does, where it went down,
        // how far it travels before it is no tap, the box it began with, and
        // whether it has moved past a tap.
        private int _pointer = NoPointer;
        private ArrangeDrag _drag;
        private int _dragged = -1;
        private double _sx, _sy;
        private bool _touch;
        // Windows' drag distance, along and down, in the display's pixels.
        private double _mouseDragX = MouseDragDefault, _mouseDragY = MouseDragDefault;
        private PadRect _from;
        private bool _moved;
        // The screen changed during a drag: its size is taken and the pad
        // placed again when the drag ends, since the drag's numbers are the
        // old screen's.
        private bool _missedFit;
        private double _nextWidth, _nextHeight;

        /// <param name="pad">The pad to arrange, as the store keeps it, or a
        /// new one from a starter with no id.</param>
        /// <param name="width">The screen's width in pixels.</param>
        /// <param name="height">The screen's height in pixels.</param>
        /// <param name="newStickMode">New Sticks: "floating" or "fixed", what
        /// a stick added here plays as.</param>
        /// <param name="newDpadWays">New D-Pads: 8 or 4.</param>
        public TouchControllerArrangeSession(TouchControllerPad pad, double width, double height, string newStickMode, int newDpadWays)
        {
            if (pad == null) throw new ArgumentNullException(nameof(pad));
            Pad = PadPlacement.Read(pad);
            _firstName = pad.Name ?? "";
            _name = _firstName;
            _newStickMode = newStickMode is TouchControllerControl.StickFloating or TouchControllerControl.StickFixed ? newStickMode : null;
            _newDpadWays = newDpadWays is 4 or 8 ? newDpadWays : 0;
            Width = width;
            Height = height;
            _shown = PadPlacement.Place(Pad, Width, Height);
        }

        /// <summary>The pad as it is being arranged.</summary>
        public FitPad Pad { get; }

        public double Width { get; private set; }
        public double Height { get; private set; }

        /// <summary>The pad as it is drawn on this screen: the arrangement
        /// drawn, whether it is this screen's own, the scale and each
        /// control's box in pixels.</summary>
        public PadPlacementResult Shown => _shown;

        public int Count => Pad.Controls.Count;

        /// <summary>Raised after anything drawn or shown on the panel
        /// changed.</summary>
        public event Action Changed;

        /// <summary>Counts the changes to which controls the pad has and what
        /// they say: a control added or removed, a label written. The surface
        /// looks the labels up again when it moves on.</summary>
        public int Structure { get; private set; }

        // ── State the panel shows ──

        /// <summary>The picked control, or -1. Nothing is picked as Arrange
        /// opens.</summary>
        public int Picked => _picked;

        public FitControl PickedControl => _picked >= 0 && _picked < Count ? Pad.Controls[_picked] : null;

        /// <summary>Grid: moves and sizes snap to a step of
        /// <see cref="PadPlacement.Grid"/> units. On as Arrange opens, so
        /// controls placed by a finger line up.</summary>
        public bool Grid
        {
            get => _grid;
            set
            {
                if (_grid == value) return;
                _grid = value;
                Raise();
            }
        }

        /// <summary>The pad's name as typed. An empty one keeps the name the
        /// pad came with.</summary>
        public string Name
        {
            get => _name;
            set
            {
                value ??= "";
                if (_name == value) return;
                _name = value;
                Raise();
            }
        }

        /// <summary>The line the panel shows now.</summary>
        public ArrangeNotice Notice
            => _notice != ArrangeNotice.None ? _notice
             : Count >= MostControls ? ArrangeNotice.Full
             : Count > 0 && !_shown.Own ? ArrangeNotice.Fitted
             : ArrangeNotice.None;

        /// <summary>Auto-fit: shown when this screen has an arrangement of
        /// its own and the pad has one for the other way of holding the
        /// screen too, which it can be fitted from instead.</summary>
        public bool CanAutoFit => _shown.Own && Pad.Faces[0] != 0 && Pad.Faces[1] != 0;

        public bool CanAdd => Count < MostControls;

        public bool CanRemove => PickedControl != null;

        /// <summary>A control or the grip is being dragged: the panel stands
        /// aside and lets touches through, so a control can be put where it
        /// is.</summary>
        public bool ToolsAside => _drag != ArrangeDrag.None && _moved;

        public ArrangeDrag Drag => _drag;

        /// <summary>The grid's step in pixels: <see cref="PadPlacement.Grid"/>
        /// units, the same along and down, so what snaps to it keeps its
        /// shape.</summary>
        public double GridStep => PadPlacement.Grid * Math.Min(Width, Height) / PadPlacement.Short;

        /// <summary>The pixels one unit is drawn at on this screen.</summary>
        public double Unit => Math.Min(Width, Height) / PadPlacement.Short;

        /// <summary>The grip's middle in the arrangement drawn, as shares of
        /// the screen.</summary>
        public PadGripPlace GripPlace => PadGripMark.Of(Pad, _shown.Face, Width, Height);

        /// <summary>The grip's box in pixels.</summary>
        public PadRect GripRect => PadGripMark.Rect(GripPlace, Width, Height);

        /// <summary>A control's box in pixels.</summary>
        public PadRect RectOf(int i) => _shown.Rects[i];

        /// <summary>Where a control's round handle is and how far it reaches,
        /// in pixels: the lower right corner, as large as PadRenderer draws a
        /// picked control's, and never smaller than a finger needs.</summary>
        public (double X, double Y, double Reach) HandleOf(int i)
        {
            var r = _shown.Rects[i];
            double scale = _shown.Scale > 0 ? _shown.Scale : Unit;
            return (r.Right, r.Bottom, Math.Max(HandleLeastReach, Math.Max(16, 5.6 * scale) / 2));
        }

        // ── Pointers ──

        /// <summary>A pointer went down at (x, y) in the screen's pixels: on
        /// a handle it sizes that control, on the grip it moves the grip, on
        /// a control it picks the control and moves it. A pointer down on
        /// nothing lets go of the picked control. A second pointer while one
        /// works is passed over. <paramref name="touch"/> says a finger, which
        /// travels further than a mouse before a tap is a drag.</summary>
        public void Down(int pointer, double x, double y, bool touch = false)
        {
            if (_pointer != NoPointer) return;
            _notice = ArrangeNotice.None;
            int handle = HandleAt(x, y);
            if (handle >= 0)
            {
                Begin(pointer, ArrangeDrag.Resize, handle, x, y, touch);
                Pick(handle);
                return;
            }
            if (Contains(GripRect, x, y))
            {
                Begin(pointer, ArrangeDrag.Grip, -1, x, y, touch);
                Raise();
                return;
            }
            int control = ControlAt(x, y);
            if (control >= 0)
            {
                Begin(pointer, ArrangeDrag.Move, control, x, y, touch);
                Pick(control);
                return;
            }
            Pick(-1);
        }

        private void Begin(int pointer, ArrangeDrag drag, int index, double x, double y, bool touch)
        {
            _pointer = pointer;
            _touch = touch;
            _drag = drag;
            _dragged = index;
            _sx = x;
            _sy = y;
            _moved = false;
        }

        /// <summary>The pointer at work moved to (x, y). Past a tap's slop,
        /// the first move takes this screen for the pad, and from then on the
        /// control or the grip follows, snapped to the grid, inside the
        /// screen.</summary>
        public void Move(int pointer, double x, double y)
        {
            if (pointer != _pointer || _drag == ArrangeDrag.None) return;
            double dx = x - _sx, dy = y - _sy;
            if (!_moved)
            {
                if (!PastTap(dx, dy)) return;
                _moved = true;
                TakeScreen();
                _from = _drag == ArrangeDrag.Grip ? GripRect : _shown.Rects[_dragged];
            }
            if (_drag == ArrangeDrag.Grip)
                Pad.Grip[_shown.Face] = PadGripMark.MiddleOf(Moved(_from, dx, dy), Width, Height);
            else if (_drag == ArrangeDrag.Move)
                KeepBox(_dragged, Moved(_from, dx, dy));
            else
                KeepBox(_dragged, Resized(_dragged, _from, dx, dy));
            Raise();
        }

        /// <summary>Windows' drag distance in the display's pixels, along
        /// and down (SM_CXDRAG and SM_CYDRAG at the display's scale): a mouse
        /// that stays this near where it went down, on either side, has
        /// clicked, as it has for every drag Windows starts.</summary>
        public void SetMouseDragDistance(double along, double down)
        {
            _mouseDragX = double.IsFinite(along) && along > 0 ? along : MouseDragDefault;
            _mouseDragY = double.IsFinite(down) && down > 0 ? down : MouseDragDefault;
        }

        public double MouseDragX => _mouseDragX;
        public double MouseDragY => _mouseDragY;

        /// <summary>Whether a pointer has travelled past a tap: a finger
        /// past <see cref="TouchSlop"/> in any way, a mouse out of Windows'
        /// drag rectangle.</summary>
        private bool PastTap(double dx, double dy)
            => _touch ? dx * dx + dy * dy >= TouchSlop * TouchSlop
                      : Math.Abs(dx) >= _mouseDragX || Math.Abs(dy) >= _mouseDragY;

        /// <summary>Ends the drag in hand where it is, before a command that
        /// adds, removes or places again the controls it counts by. A screen
        /// change the drag held back is taken, and the pad placed on it, so
        /// the command works on the screen as it is.</summary>
        private void EndDrag()
        {
            if (_pointer == NoPointer) return;
            _pointer = NoPointer;
            _drag = ArrangeDrag.None;
            _dragged = -1;
            _moved = false;
            if (_missedFit)
            {
                _missedFit = false;
                Width = _nextWidth;
                Height = _nextHeight;
                Fit();
            }
        }

        /// <summary>The pointer at work lifted: the drag ends where it is.</summary>
        public void Up(int pointer)
        {
            if (pointer != _pointer) return;
            _pointer = NoPointer;
            bool was = _drag != ArrangeDrag.None;
            _drag = ArrangeDrag.None;
            _dragged = -1;
            _moved = false;
            if (_missedFit)
            {
                _missedFit = false;
                Width = _nextWidth;
                Height = _nextHeight;
                Fit();
            }
            if (was) Raise();
        }

        /// <summary>The surface lost the pointer at work (its capture went
        /// elsewhere, a touch was canceled): the drag ends where it is, as at
        /// a lift.</summary>
        public void Lost(int pointer) => Up(pointer);

        /// <summary>Whether a pointer is at work.</summary>
        public bool PointerDown => _pointer != NoPointer;

        /// <summary>The screen changed its size or the way it is held. A drag
        /// in hand is finished first, since its numbers are the old
        /// screen's, and the pad is placed again when it ends.</summary>
        public void ScreenChanged(double width, double height)
        {
            if (_drag != ArrangeDrag.None)
            {
                _missedFit = width != Width || height != Height;
                _nextWidth = width;
                _nextHeight = height;
                return;
            }
            if (width == Width && height == Height) return;
            Width = width;
            Height = height;
            Fit();
        }

        // ── The panel's commands ──

        /// <summary>Picks a control, or none with -1.</summary>
        public void Pick(int index)
        {
            if (index < -1 || index >= Math.Min(Count, _shown.Rects.Length)) index = -1;
            _picked = index;
            Raise();
        }

        /// <summary>Picks the next control (1) or the previous one (-1),
        /// round at either end: the keyboard's way to a control.</summary>
        public void PickStep(int step)
        {
            if (Count == 0) return;
            int from = _picked < 0 ? (step > 0 ? -1 : 0) : _picked;
            Pick(((from + step) % Count + Count) % Count);
        }

        /// <summary>Add: a new control of the kind and slot, at the free place
        /// nearest the screen's middle (PadPlacement.Add), picked. A button is
        /// round, as its square size is drawn. A stick takes New Sticks, a
        /// D-pad New D-Pads and a trigger slides. False when the pad holds as
        /// many controls as the store keeps.</summary>
        public bool Add(string kind, int code)
        {
            if (!TouchControllerControlKinds.IsKind(kind) || !CanAdd) return false;
            EndDrag();
            _notice = ArrangeNotice.None;
            TakeScreen();
            var wd = PadPlacement.Add(Pad, kind, code, "", Width, Height);
            var c = wd.Choices;
            switch (kind)
            {
                case TouchControllerControlKinds.Button: c.Shape = TouchControllerControl.ShapeRound; break;
                case TouchControllerControlKinds.Stick: c.StickMode = _newStickMode; break;
                case TouchControllerControlKinds.Dpad: c.DpadWays = _newDpadWays; break;
                case TouchControllerControlKinds.Slider: c.TriggerStyle = TouchControllerControl.TriggerSlide; break;
            }
            Structure++;
            Fit();
            Pick(Count - 1);
            return true;
        }

        /// <summary>Remove: the picked control leaves the pad, from both
        /// arrangements.</summary>
        public bool Remove()
        {
            if (PickedControl == null) return false;
            EndDrag();
            _notice = ArrangeNotice.None;
            Pad.Controls.RemoveAt(_picked);
            _picked = -1;
            Structure++;
            Fit();
            return true;
        }

        /// <summary>Auto-fit: gives up this screen's own arrangement, and the
        /// pad is fitted here again from the one made for the other way of
        /// holding the screen (PadPlacement.AutoFit).</summary>
        public bool AutoFit()
        {
            if (!CanAutoFit) return false;
            EndDrag();
            if (!PadPlacement.AutoFit(Pad, Width, Height)) return false;
            _notice = ArrangeNotice.None;
            _picked = -1;
            Fit();
            return true;
        }

        /// <summary>A button's shape. Round makes its box square around its
        /// middle on this screen, as a round button is drawn. Pill makes it
        /// twice as wide as it is tall, since a button drawn nearly round is
        /// round.</summary>
        public bool SetShape(string shape)
        {
            var wd = PickedControl;
            if (wd?.Kind != TouchControllerControlKinds.Button || shape is not (TouchControllerControl.ShapeRound or TouchControllerControl.ShapePill)) return false;
            if (wd.Choices.Shape == shape) return false;
            TakeScreen();
            var r = _shown.Rects[_picked];
            if (shape == TouchControllerControl.ShapeRound)
            {
                double side = Math.Min(r.W, r.H);
                r = new PadRect(r.X + (r.W - side) / 2, r.Y + (r.H - side) / 2, side, side);
            }
            else if (PadPlacement.NearSquare(r.W, r.H))
            {
                double w = Math.Min(Width, 2 * r.H);
                r = new PadRect(Math.Clamp(r.X + (r.W - w) / 2, 0, Math.Max(0, Width - w)), r.Y, w, r.H);
                // A screen too narrow for a pill keeps the button round.
                if (PadPlacement.NearSquare(r.W, r.H)) return false;
            }
            wd.Choices.Shape = shape;
            KeepBox(_picked, r);
            Raise();
            return true;
        }

        /// <summary>A stick's mode: floating (its base lands where the thumb
        /// does) or fixed.</summary>
        public bool SetStickMode(string mode)
        {
            var wd = PickedControl;
            if (wd?.Kind != TouchControllerControlKinds.Stick || mode is not (TouchControllerControl.StickFloating or TouchControllerControl.StickFixed)) return false;
            if (wd.Choices.StickMode == mode || (mode == TouchControllerControl.StickFixed && wd.Choices.StickMode == null)) return false;
            wd.Choices.StickMode = mode;
            Raise();
            return true;
        }

        /// <summary>A D-pad's ways: 8 or 4.</summary>
        public bool SetDpadWays(int ways)
        {
            var wd = PickedControl;
            if (wd?.Kind != TouchControllerControlKinds.Dpad || ways is not (4 or 8)) return false;
            if (wd.Choices.DpadWays == ways || (ways == 8 && wd.Choices.DpadWays == 0)) return false;
            wd.Choices.DpadWays = ways;
            Raise();
            return true;
        }

        /// <summary>A trigger's style: slide (how far the thumb travels is
        /// how far it pulls) or press.</summary>
        public bool SetTriggerStyle(string style)
        {
            var wd = PickedControl;
            if (wd?.Kind != TouchControllerControlKinds.Slider || style is not (TouchControllerControl.TriggerSlide or TouchControllerControl.TriggerPress)) return false;
            if (wd.Choices.TriggerStyle == style || (style == TouchControllerControl.TriggerSlide && wd.Choices.TriggerStyle == null)) return false;
            wd.Choices.TriggerStyle = style;
            Raise();
            return true;
        }

        /// <summary>The picked control's label, the words it shows when the
        /// Labels setting shows them as written. Empty shows its slot's
        /// name.</summary>
        public bool SetLabel(string label)
        {
            var wd = PickedControl;
            if (wd == null) return false;
            // The box keeps what is typed, a space at its end included, so
            // the next word can follow it. Done keeps the label as the store
            // does (Result).
            label ??= "";
            if (label.Length > LabelMost) label = TouchControllerPadRules.LabelOf(label);
            if (wd.Label == label) return false;
            wd.Label = label;
            wd.Choices.Label = label;
            Structure++;
            Raise();
            return true;
        }

        /// <summary>The keyboard's move: the picked control by
        /// <paramref name="stepsX"/> grid steps along and
        /// <paramref name="stepsY"/> down, or with <paramref name="size"/> its
        /// size by as much, as a drag of that many steps would. Without Grid
        /// a step is one unit.</summary>
        public bool Nudge(int stepsX, int stepsY, bool size)
        {
            if (PickedControl == null || _drag != ArrangeDrag.None || (stepsX == 0 && stepsY == 0)) return false;
            _notice = ArrangeNotice.None;
            TakeScreen();
            double step = _grid ? GridStep : Unit;
            var from = _shown.Rects[_picked];
            var r = size ? Resized(_picked, from, stepsX * step, stepsY * step) : Moved(from, stepsX * step, stepsY * step);
            KeepBox(_picked, r);
            Raise();
            return true;
        }

        /// <summary>The panel's line for a Done the store would refuse.</summary>
        public void Say(ArrangeNotice notice)
        {
            _notice = notice;
            Raise();
        }

        /// <summary>The pad as Done saves it, in the store's format: the
        /// name typed, or the name it came with when none is, and each label,
        /// as the store keeps them (TouchControllerPadRules).</summary>
        public TouchControllerPad Result()
        {
            string typed = TouchControllerPadRules.TypedName(_name);
            Pad.Name = typed.Length > 0 ? typed : _firstName;
            var pad = PadPlacement.Write(Pad);
            foreach (var control in pad.Controls) control.Label = TouchControllerPadRules.LabelOf(control.Label);
            return pad;
        }

        /// <summary>The pad as it is drawn now, for the renderer: each
        /// control at its box on this screen, with the labels given (one per
        /// control, in the pad's order).</summary>
        public PadScene Scene(IReadOnlyList<string> labels)
        {
            var placement = new PadPlacementResult
            {
                Face = _shown.Face,
                Own = _shown.Own,
                Scale = _shown.Scale > 0 ? _shown.Scale : Unit,
                Natural = _shown.Natural,
                Rects = (PadRect[])_shown.Rects.Clone(),
                Clusters = (int[])_shown.Clusters.Clone(),
            };
            var pad = PadPlacement.Write(Pad);
            var scene = new PadScene(pad, placement, Width, Height);
            for (int i = 0; i < scene.Count; i++) scene.Labels[i] = labels != null && i < labels.Count ? labels[i] : null;
            return scene;
        }

        // ── The editing rules ──

        /// <summary>A middle snapped to the grid when Grid is on. The grid's
        /// lines run through the screen's middle, as PPSSPP's editor lays its
        /// grid out from the middle and snaps a control's middle to it
        /// (TouchControlLayoutScreen.cpp ControlLayoutView::Touch, SnapGrid),
        /// so a control put left of the middle and its mirror right of it
        /// stand alike, and controls of different sizes line up by their
        /// middles. A half rounds up.</summary>
        public double SnapMiddle(double v, double length)
        {
            if (!_grid) return v;
            double step = GridStep, mid = length / 2;
            return step > 0 ? mid + Math.Floor((v - mid) / step + 0.5) * step : v;
        }

        /// <summary>A side snapped to whole grid steps when Grid is on.</summary>
        public double SnapSize(double v)
        {
            if (!_grid) return v;
            double step = GridStep;
            return step > 0 ? Math.Floor(v / step + 0.5) * step : v;
        }

        /// <summary>A box moved by (dx, dy) from where it began, its middle
        /// snapped, kept inside the screen. The pad is placed again from its
        /// arrangement on every screen, and a control off the screen would
        /// shrink the whole pad, so no part of one leaves the screen, where
        /// PPSSPP lets half of one go.</summary>
        public PadRect Moved(PadRect from, double dx, double dy)
        {
            double mx = SnapMiddle(from.X + from.W / 2 + dx, Width), my = SnapMiddle(from.Y + from.H / 2 + dy, Height);
            double x = Math.Max(0, Math.Min(Width - from.W, mx - from.W / 2));
            double y = Math.Max(0, Math.Min(Height - from.H, my - from.H / 2));
            return new PadRect(x, y, from.W, from.H);
        }

        /// <summary>The least side a control is sized to on this screen:
        /// <see cref="PadPlacement.Smallest"/> units or
        /// <see cref="LeastSidePixels"/>, the larger, never more than the
        /// screen.</summary>
        public double LeastSide => Math.Min(Math.Min(Width, Height), Math.Max(PadPlacement.Smallest * Unit, LeastSidePixels));

        /// <summary>A control's box sized by (dx, dy) from where it began,
        /// from its upper left corner, as the handle at its lower right is
        /// dragged (GlassPad's LayoutEditor): never smaller than
        /// <see cref="LeastSide"/>, never past the screen's right or bottom
        /// edge, each side snapped to whole grid steps. A stick and a D-pad
        /// stay as wide as they are tall. A button drawn nearly round is
        /// round, and drawn wide or tall it is a pill: its shape follows its
        /// box.</summary>
        public PadRect Resized(int i, PadRect from, double dx, double dy)
        {
            var wd = Pad.Controls[i];
            double least = LeastSide;
            double mostW = Width - from.X, mostH = Height - from.Y;
            double w, h;
            if (PadPlacement.IsSquare(wd.Kind))
            {
                w = h = Math.Max(least, Math.Min(Math.Min(mostW, mostH), SnapSize(Math.Max(from.W + dx, from.H + dy))));
            }
            else
            {
                w = Math.Max(least, Math.Min(mostW, SnapSize(from.W + dx)));
                h = Math.Max(least, Math.Min(mostH, SnapSize(from.H + dy)));
                if (wd.Kind == TouchControllerControlKinds.Button)
                {
                    bool round = PadPlacement.NearSquare(w, h);
                    if (round) w = h = Math.Min(w, h);
                    wd.Choices.Shape = round ? TouchControllerControl.ShapeRound : TouchControllerControl.ShapePill;
                }
            }
            return new PadRect(from.X, from.Y, w, h);
        }

        /// <summary>The first edit on a screen makes the pad as it is drawn
        /// here the pad's own arrangement for a screen held this way. Until
        /// then a pad built on another screen is only fitted to this one
        /// (PadPlacement.Adopt). The grip goes with it where it is
        /// drawn, so the edit moves nothing else.</summary>
        private void TakeScreen()
        {
            if (_shown.Own && Math.Abs(Pad.Faces[_shown.Face] - Width / Height) < 1e-6) return;
            int way = PadPlacement.Held(Width, Height);
            var drawn = Pad.Grip[_shown.Face];
            PadPlacement.Adopt(Pad, _shown.Rects, Width, Height);
            if (Pad.Grip[way] == null && drawn != null) Pad.Grip[way] = drawn;
            _shown = PadPlacement.Place(Pad, Width, Height);
        }

        /// <summary>Keeps a moved or sized control's box as the pad's in the
        /// arrangement drawn, as shares of the screen.</summary>
        private void KeepBox(int i, PadRect r)
        {
            _shown.Rects[i] = r;
            var wd = Pad.Controls[i];
            wd.At[_shown.Face] = new PadRect(r.X / Width, r.Y / Height, r.W / Width, r.H / Height);
            if (wd.Kind == TouchControllerControlKinds.Button && wd.Choices.Shape == TouchControllerControl.ShapeRound) SquareOther(wd);
        }

        /// <summary>A round button is square in each arrangement, so its
        /// box in the other one is made square around its middle, as wide as
        /// it was short: round there too, and no wider outline than its
        /// circle when that arrangement is arranged.</summary>
        private void SquareOther(FitControl wd)
        {
            int other = 1 - _shown.Face;
            if (Pad.Faces[other] == 0 || wd.At[other] is not { } at) return;
            var b = PadPlacement.Board(Pad.Faces[other]);
            double w = at.W * b.W, h = at.H * b.H;
            if (w == h) return;
            double side = Math.Min(w, h);
            double x = at.X * b.W + (w - side) / 2, y = at.Y * b.H + (h - side) / 2;
            wd.At[other] = new PadRect(x / b.W, y / b.H, side / b.W, side / b.H);
        }

        /// <summary>Places the pad on the screen as it is now.</summary>
        private void Fit()
        {
            _shown = PadPlacement.Place(Pad, Width, Height);
            if (_picked >= Math.Min(Count, _shown.Rects.Length)) _picked = -1;
            Raise();
        }

        // ── Hit tests ──

        private static bool Contains(PadRect r, double x, double y) => x >= r.X && y >= r.Y && x <= r.Right && y <= r.Bottom;

        /// <summary>The control whose handle the point is on: the picked
        /// control's first, then the one drawn last, or -1.</summary>
        public int HandleAt(double x, double y)
        {
            int n = Math.Min(Count, _shown.Rects.Length);
            bool On(int i)
            {
                var (hx, hy, reach) = HandleOf(i);
                double ex = x - hx, ey = y - hy;
                return ex * ex + ey * ey <= reach * reach;
            }
            if (_picked >= 0 && _picked < n && On(_picked)) return _picked;
            for (int i = n - 1; i >= 0; i--)
                if (On(i)) return i;
            return -1;
        }

        /// <summary>The control whose box the point is in, the one drawn last
        /// when boxes overlap, or -1.</summary>
        public int ControlAt(double x, double y)
        {
            int n = Math.Min(Count, _shown.Rects.Length);
            for (int i = n - 1; i >= 0; i--)
                if (Contains(_shown.Rects[i], x, y)) return i;
            return -1;
        }

        private void Raise() => Changed?.Invoke();
    }
}
