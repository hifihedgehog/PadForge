using System;
using System.Collections.Generic;
using System.Threading;

namespace PadForge.Engine
{
    /// <summary>
    /// What the Touch Controller's device has (#599): the showing pad's
    /// axes, buttons and hat (<see cref="TouchControllerGamepadSurface"/>), a touchpad of
    /// <see cref="TouchControllerDevice.MaxFingers"/> fingers when the pad
    /// has a touch area, and where each axis rests. Immutable.
    /// </summary>
    public sealed class TouchControllerSurface
    {
        /// <summary>No controls: no pad shows.</summary>
        public static readonly TouchControllerSurface Empty = new(TouchControllerGamepadSurface.Empty, Array.Empty<int>(), false);

        private readonly int[] _slideAxes;

        private TouchControllerSurface(TouchControllerGamepadSurface controls, int[] slideAxes, bool touchArea)
        {
            Controls = controls;
            _slideAxes = slideAxes;
            HasTouchArea = touchArea;
        }

        /// <summary>
        /// The surface of a pad whose sticks drive <paramref name="stickAxes"/>
        /// (each stick its first axis and the next), whose triggers drive
        /// <paramref name="slideAxes"/>, with those buttons, a hat when it has
        /// a D-pad and a touchpad when it has a touch area. A stick's axis
        /// rests at the middle and a trigger's at 0. An axis a stick and a
        /// trigger both drive rests at the middle, as the stick's.
        /// </summary>
        public static TouchControllerSurface Of(IEnumerable<int> stickAxes, IEnumerable<int> slideAxes,
            IEnumerable<int> buttons, bool hasPov, bool hasTouchArea)
        {
            var sticks = new SortedSet<int>(stickAxes ?? Array.Empty<int>());
            var slides = new SortedSet<int>();
            foreach (int a in slideAxes ?? Array.Empty<int>())
                if (!sticks.Contains(a)) slides.Add(a);
            var all = new SortedSet<int>(sticks);
            all.UnionWith(slides);
            var controls = TouchControllerGamepadSurface.Of(all, buttons, hasPov);
            var slideList = new List<int>();
            foreach (int a in slides) if (controls.HasAxis(a)) slideList.Add(a);
            return new TouchControllerSurface(controls, slideList.ToArray(), hasTouchArea);
        }

        /// <summary>The axes, buttons and hat.</summary>
        internal TouchControllerGamepadSurface Controls { get; }

        /// <summary>Whether the pad has a touch area: the device's touchpad.</summary>
        public bool HasTouchArea { get; }

        /// <summary>Where an axis rests: 0 for a trigger's, the middle
        /// (32767) for any other.</summary>
        public int RestOf(int axis) => Array.IndexOf(_slideAxes, axis) >= 0 ? 0 : TouchControllerDevice.AxisMiddle;

        public bool SameAs(TouchControllerSurface other)
            => other != null && HasTouchArea == other.HasTouchArea && Controls.SameAs(other.Controls)
               && _slideAxes.AsSpan().SequenceEqual(other._slideAxes);
    }

    /// <summary>
    /// The Touch Controller's device (#599): the pad the user built, shown
    /// over the game, as a device like any other. It has one row on the
    /// Devices page, of the Gamepad kind, and is assigned and mapped as a
    /// physical pad is. Its surface is exactly the showing pad's controls
    /// (<see cref="SetSurface"/>), so the picker offers only what the pad
    /// can send.
    ///
    /// <para>The touch windows' own thread writes the state through the
    /// setters and <see cref="Edit{T}"/>, copy-on-write, as a device that
    /// writes its own state keeps it (<see cref="TouchControllerStateCell"/>,
    /// the way of <see cref="ProgramDevice"/>): each change
    /// clones the state under a lock, edits it and publishes it, and the
    /// poll thread's read takes one Volatile.Read with no lock, so the
    /// engine sees a touch on its next pass, with no UI timer between. A
    /// change that sets what is already set publishes nothing. A control
    /// the surface does not have is left out, so a touch still landing on a
    /// pad that was just changed cannot reach a control the new one
    /// lacks.</para>
    ///
    /// <para>It has no motor, so it reports no rumble and refuses one.
    /// Press Rumble pulses the rumble devices on the same virtual
    /// controller instead.</para>
    /// </summary>
    public sealed class TouchControllerDevice : ISdlInputDevice
    {
        /// <summary>PadForge's in-program vendor id, with a product id in
        /// the input sources' 0xCA7x range, below the Touchpad Overlay's
        /// 0xCA7F
        /// (HMaestroProfileCatalog.BuildCustomProfile names the ranges).</summary>
        public const ushort TouchControllerVendorId = 0xBEEF;
        public const ushort TouchControllerProductId = 0xCA7D;

        /// <summary>One product and one instance for every pad: a screen
        /// shows one pad at a time, so one row serves every pad, its
        /// assignment and mapping kept when the pad changes.</summary>
        public static readonly Guid TouchControllerProductGuid = new Guid("BEBC0000-0000-0000-0000-CAFEFACE0003");
        public static readonly Guid TouchControllerInstanceGuid = new Guid("BEBC0001-0000-0000-0000-CAFEFACE0003");

        /// <summary>The device's path, of PadForge's own scheme. The Devices
        /// page and the mapping lists name the device from it in the
        /// language in use.</summary>
        public const string TouchControllerPath = "overlay://pad";

        /// <summary>The device's name as its row keeps it. The name shown
        /// comes from <see cref="TouchControllerPath"/> in the language in
        /// use.</summary>
        public const string ProductName = "Touch Controller";

        /// <summary>A touch area's fingers: the Windows Precision Touchpad
        /// ceiling, as the Touchpad Overlay has.</summary>
        public const int MaxFingers = TouchpadOverlayDevice.OverlayMaxFingers;

        /// <summary>The gamepad layout's six axes.</summary>
        public const int AxisSlots = 6;

        /// <summary>The standard XInput-shaped buttons, A to Guide.</summary>
        public const int StandardButtons = 11;

        /// <summary>The touchpad click's slot.</summary>
        public const int TouchpadClick = 16;

        /// <summary>The last of the gamepad layout's extended buttons, Misc
        /// 6: as far as the device's slot range reaches
        /// (TouchControllerGamepadSurface.ExtendedMax, NumButtons).</summary>
        public const int LastExtendedButton = 21;

        /// <summary>A stick's axis at rest: the middle of 0 to 65535.</summary>
        public const int AxisMiddle = 32767;

        private readonly TouchControllerStateCell _cell;
        private TouchControllerSurface _surface = TouchControllerSurface.Empty;
        private volatile bool _attached;
        private int _nextContact = 1;
        private readonly TouchControllerEdit _edit;

        public TouchControllerDevice()
        {
            _cell = new TouchControllerStateCell(RestState(TouchControllerSurface.Empty));
            _edit = new TouchControllerEdit(this);
            SdlInstanceId = SyntheticInstanceId.From(TouchControllerPath);
        }

        /// <summary>The surface in force.</summary>
        public TouchControllerSurface Surface => Volatile.Read(ref _surface);

        /// <summary>
        /// Takes the showing pad's controls as the device's surface. When it
        /// differs from the one in force, every control goes to its rest, as
        /// a program device's state does when it declares a new shape
        /// (ProgramDevice.Reshape), and <see cref="CapabilitiesChanged"/> is
        /// raised for the device's row to read the surface again, as a
        /// program device's row does when it declares a new shape. False, and
        /// nothing changed,
        /// when it is the same.
        /// </summary>
        public bool SetSurface(TouchControllerSurface surface)
        {
            surface ??= TouchControllerSurface.Empty;
            lock (_cell.Gate)
            {
                if (Volatile.Read(ref _surface).SameAs(surface)) return false;
                Volatile.Write(ref _surface, surface);
                _cell.PublishHeld(RestState(surface));
            }
            CapabilitiesChanged?.Invoke();
            return true;
        }

        /// <summary>Raised after <see cref="SetSurface"/> changes the
        /// surface, on the caller's thread.</summary>
        public event Action CapabilitiesChanged;

        private static CustomInputState RestState(TouchControllerSurface surface)
        {
            // Every standard axis rests as a gamepad's does, sticks at the
            // middle and triggers at 0, the pad's own axes as its
            // controls rest. The row and its mapping stay from pad to pad,
            // so an axis the showing pad lacks can still be mapped, and at 0
            // a stick's axis reads as pushed to its corner.
            var s = new CustomInputState();
            for (int i = 0; i < TouchControllerDevice.AxisSlots; i++) s.Axis[i] = i is 2 or 5 ? 0 : AxisMiddle;
            foreach (int axis in surface.Controls.Axes) s.Axis[axis] = surface.RestOf(axis);
            if (surface.HasTouchArea)
            {
                var pad = new TouchpadInputState(MaxFingers);
                for (int f = 0; f < MaxFingers; f++) pad.FingerContactId[f] = -1;
                s.Touchpads = new[] { pad };
            }
            return s;
        }

        // ── The state API, called on the touch windows' thread ──

        /// <summary>A button pressed or let go.</summary>
        public void SetButton(int code, bool down) => Edit((code, down), static (e, a) => e.SetButton(a.code, a.down));

        /// <summary>An axis, 0 to 65535: a trigger's pull from 0, a stick's
        /// axis with its middle at <see cref="AxisMiddle"/>.</summary>
        public void SetAxis(int code, int value) => Edit((code, value), static (e, a) => e.SetAxis(a.code, a.value));

        /// <summary>A stick's two axes, <paramref name="firstAxis"/> and the
        /// next, in one change, so they never land on two passes.</summary>
        public void SetStick(int firstAxis, int x, int y)
            => Edit((firstAxis, x, y), static (e, a) => { e.SetAxis(a.firstAxis, a.x); e.SetAxis(a.firstAxis + 1, a.y); });

        /// <summary>The D-pad's hat, in hundredths of a degree from up,
        /// clockwise, or -1 at rest.</summary>
        public void SetHat(int centidegrees) => Edit(centidegrees, static (e, v) => e.SetHat(v));

        /// <summary>A finger of the touch area, 0 to
        /// <see cref="MaxFingers"/> - 1: its place as shares of the area,
        /// 0 to 1, and whether it is down. A finger that lands gets a new
        /// contact id, so PadForge's gestures tell a finger that stays from a
        /// new touch in the same slot.</summary>
        public void SetFinger(int finger, float x, float y, bool down, float pressure = 1f)
            => Edit((finger, x, y, down, pressure), static (e, a) => e.SetFinger(a.finger, a.x, a.y, a.down, a.pressure));

        /// <summary>The touch area's click, on button 16 and the touchpad's
        /// click, where every touchpad device carries it.</summary>
        public void SetTouchpadClick(bool down) => Edit(down, static (e, v) => e.SetTouchpadClick(v));

        /// <summary>Everything let go at once: buttons up, axes at rest, the
        /// hat centered, fingers lifted and the click up. Called on hide,
        /// engine stop, a lost capture, a display change and PadForge
        /// closing, so nothing stays held.</summary>
        public void ReleaseAll()
        {
            lock (_cell.Gate)
            {
                var surface = Volatile.Read(ref _surface);
                if (AtRest(_cell.Published, surface)) return;
                _cell.PublishHeld(RestState(surface));
            }
        }

        private static bool AtRest(CustomInputState s, TouchControllerSurface surface)
        {
            var c = surface.Controls;
            foreach (int b in c.Buttons) if (s.Buttons[b]) return false;
            if (s.Buttons[TouchControllerDevice.TouchpadClick]) return false;
            foreach (int a in c.Axes) if (s.Axis[a] != surface.RestOf(a)) return false;
            if (s.Povs[0] != -1) return false;
            var pad = s.Touchpads is { Length: > 0 } ? s.Touchpads[0] : null;
            if (pad != null)
            {
                if (pad.Clicked) return false;
                for (int f = 0; f < pad.MaxFingers; f++) if (pad.FingerDown[f]) return false;
            }
            return true;
        }

        /// <summary>
        /// Several controls as one change, published in one swap: one pointer
        /// message's every touch. <paramref name="edit"/> runs under the
        /// device's lock with an editor that is valid only inside it, and
        /// must not call the device's own setters. A static lambda with its
        /// values in <paramref name="arg"/> keeps the call free of
        /// allocations beyond the one clone a change makes.
        /// </summary>
        public void Edit<T>(T arg, Action<TouchControllerEdit, T> edit)
        {
            lock (_cell.Gate)
            {
                _edit.Begin(Volatile.Read(ref _surface), _cell.Published);
                try { edit(_edit, arg); }
                finally
                {
                    var changed = _edit.End();
                    if (changed != null) _cell.PublishHeld(changed);
                }
            }
        }

        internal int NextContact() => _nextContact++;

        /// <summary>Whether the device is registered with the engine. The
        /// Touch Controller's service sets it.</summary>
        public void SetAttached(bool attached) => _attached = attached;

        // ── ISdlInputDevice ──

        public uint SdlInstanceId { get; }
        public string Name => ProductName;

        /// <summary>The gamepad layout's six axis slots.
        /// <see cref="SupportedAxisIndices"/> says which the pad has.</summary>
        public int NumAxes => TouchControllerDevice.AxisSlots;

        /// <summary>The slot range: the standard eleven, reaching to the
        /// highest extended button
        /// the pad has, and to the touchpad click when it has a touch area.
        /// <see cref="SupportedButtonIndices"/> says which buttons are real.</summary>
        public int NumButtons
        {
            get
            {
                var surface = Surface;
                int extended = surface.Controls.ExtendedMax;
                bool touch = surface.HasTouchArea;
                return extended >= 0 ? Math.Max(extended + 1, touch ? TouchControllerDevice.TouchpadClick + 1 : 0)
                    : touch ? TouchControllerDevice.TouchpadClick + 1
                    : TouchControllerDevice.StandardButtons;
            }
        }

        public int RawButtonCount => NumButtons;
        public int NumHats => Surface.Controls.HasPov ? 1 : 0;
        public int[] SupportedAxisIndices => Surface.Controls.Axes;
        public int[] SupportedButtonIndices
        {
            get
            {
                var surface = Surface;
                return surface.Controls.ButtonIndices(surface.HasTouchArea);
            }
        }
        public IntPtr GamepadHandle => IntPtr.Zero;
        public bool HasRumble => false;
        public bool HasRumbleTriggers => false;
        public bool HasHaptic => false;
        public bool HasGyro => false;
        public bool HasAccel => false;
        public bool HasTouchpad => Surface.HasTouchArea;
        public int NumTouchpads => Surface.HasTouchArea ? 1 : 0;
        public int[] TouchpadFingerCounts => Surface.HasTouchArea ? new[] { MaxFingers } : Array.Empty<int>();
        public bool? TouchpadClickSupported => Surface.HasTouchArea ? true : null;
        public HapticEffectStrategy HapticStrategy => HapticEffectStrategy.None;
        public IntPtr HapticHandle => IntPtr.Zero;
        public uint HapticFeatures => 0;
        public int NumHapticAxes => 0;
        public bool IsAttached => _attached;
        public ushort VendorId => TouchControllerVendorId;
        public ushort ProductId => TouchControllerProductId;
        public Guid InstanceGuid => TouchControllerInstanceGuid;
        public Guid ProductGuid => TouchControllerProductGuid;
        public string DevicePath => TouchControllerPath;
        public string SerialNumber => string.Empty;
        public string SdlGuid => string.Empty;

        /// <summary>The state last published, copied into a pooled buffer
        /// with no lock: the poll thread's read.</summary>
        public CustomInputState GetCurrentState(bool forceRaw = false) => _cell.ReadPooled();

        /// <summary>The state last published, for a reader off the poll
        /// thread that only reads it. Never changed after it is published.</summary>
        public CustomInputState PeekState() => _cell.Published;

        public DeviceObjectItem[] GetDeviceObjects() => Surface.Controls.Objects();

        public int GetInputDeviceType() => InputDeviceType.Gamepad;

        public bool SetRumble(ushort low, ushort high, uint durationMs = uint.MaxValue) => false;
        public bool StopRumble() => false;

        public void Dispose() => _attached = false;
    }

    /// <summary>
    /// The editor <see cref="TouchControllerDevice.Edit{T}"/> hands its
    /// callback: the same setters as the device's, applied to one copy of
    /// the state that is published once when the callback returns, and only
    /// when something changed. Valid only inside that callback.
    /// </summary>
    public sealed class TouchControllerEdit
    {
        private readonly TouchControllerDevice _device;
        private TouchControllerSurface _surface;
        private CustomInputState _from, _copy;

        internal TouchControllerEdit(TouchControllerDevice device) => _device = device;

        internal void Begin(TouchControllerSurface surface, CustomInputState from)
        {
            _surface = surface;
            _from = from;
            _copy = null;
        }

        /// <summary>The changed state, or null when nothing changed.</summary>
        internal CustomInputState End()
        {
            var changed = _copy;
            _copy = null;
            _from = null;
            return changed;
        }

        private CustomInputState Current => _copy ?? _from;

        private CustomInputState Writable => _copy ??= _from.Clone();

        public void SetButton(int code, bool down)
        {
            if (!_surface.Controls.HasButton(code) || Current.Buttons[code] == down) return;
            Writable.Buttons[code] = down;
        }

        public void SetAxis(int code, int value)
        {
            if (!_surface.Controls.HasAxis(code)) return;
            value = Math.Clamp(value, 0, 65535);
            if (Current.Axis[code] == value) return;
            Writable.Axis[code] = value;
        }

        public void SetHat(int centidegrees)
        {
            if (!_surface.Controls.HasPov) return;
            if (centidegrees < 0 || centidegrees >= 36000) centidegrees = -1;
            if (Current.Povs[0] == centidegrees) return;
            Writable.Povs[0] = centidegrees;
        }

        public void SetFinger(int finger, float x, float y, bool down, float pressure = 1f)
        {
            if (!_surface.HasTouchArea || finger < 0 || finger >= TouchControllerDevice.MaxFingers) return;
            x = Math.Clamp(float.IsFinite(x) ? x : 0f, 0f, 1f);
            y = Math.Clamp(float.IsFinite(y) ? y : 0f, 0f, 1f);
            pressure = down ? Math.Clamp(float.IsFinite(pressure) ? pressure : 1f, 0f, 1f) : 0f;
            var pad = Current.Touchpads[0];
            if (pad.FingerDown[finger] == down && pad.FingerX[finger] == x && pad.FingerY[finger] == y
                && pad.FingerPressure[finger] == pressure) return;
            var w = Writable.Touchpads[0];
            bool was = w.FingerDown[finger];
            w.FingerX[finger] = x;
            w.FingerY[finger] = y;
            w.FingerPressure[finger] = pressure;
            w.FingerDown[finger] = down;
            if (down && !was) w.FingerContactId[finger] = _device.NextContact();
            else if (!down && was) w.FingerContactId[finger] = -1;
        }

        public void SetTouchpadClick(bool down)
        {
            if (!_surface.HasTouchArea) return;
            var s = Current;
            if (s.Buttons[TouchControllerDevice.TouchpadClick] == down && s.Touchpads[0].Clicked == down) return;
            var w = Writable;
            w.Buttons[TouchControllerDevice.TouchpadClick] = down;
            w.Touchpads[0].Clicked = down;
        }

        /// <summary>Everything to rest, inside the change.</summary>
        public void ReleaseAll()
        {
            var c = _surface.Controls;
            foreach (int b in c.Buttons) SetButton(b, false);
            foreach (int a in c.Axes) SetAxis(a, _surface.RestOf(a));
            SetHat(-1);
            if (_surface.HasTouchArea)
            {
                SetTouchpadClick(false);
                for (int f = 0; f < TouchControllerDevice.MaxFingers; f++)
                    if (Current.Touchpads[0].FingerDown[f]) SetFinger(f, 0, 0, false);
            }
        }
    }

    /// <summary>
    /// The Touch Controller's axes, buttons and hat (#599), by their
    /// canonical slot numbers in SDL's gamepad layout (axes 0 Left X to 5
    /// Right Trigger, buttons as <see cref="CustomInputState"/> numbers them,
    /// one hat): the part of <see cref="TouchControllerSurface"/> a pad's
    /// sticks, triggers, buttons and D-pad provide. The device lists exactly
    /// what the showing pad's controls provide, so the picker offers only
    /// inputs the pad can send and the Devices page draws the pad that
    /// exists. Button 16, the touchpad's click, is the touch area's, so it is
    /// never on this list. Immutable: a change makes a new surface. The
    /// device and its surface are all that read it, so it is the device's
    /// own.
    /// </summary>
    internal sealed class TouchControllerGamepadSurface
    {
        internal static readonly Guid[] AxisGuids =
        {
            ObjectGuid.XAxis,  ObjectGuid.YAxis,  ObjectGuid.ZAxis,
            ObjectGuid.RxAxis, ObjectGuid.RyAxis, ObjectGuid.RzAxis
        };

        internal static readonly string[] AxisNames =
            { "Left X", "Left Y", "Left Trigger", "Right X", "Right Y", "Right Trigger" };

        internal static readonly string[] ButtonNames =
            { "A", "B", "X", "Y", "Left Shoulder", "Right Shoulder", "Back", "Start", "Left Stick Button", "Right Stick Button", "Guide" };

        /// <summary>No axes, no buttons and no hat.</summary>
        public static readonly TouchControllerGamepadSurface Empty = new(Array.Empty<int>(), Array.Empty<int>(), false);

        private TouchControllerGamepadSurface(int[] axes, int[] buttons, bool hasPov)
        {
            Axes = axes;
            Buttons = buttons;
            HasPov = hasPov;
        }

        /// <summary>The surface of those axes, buttons and hat: axes inside
        /// the six slots, buttons inside the state's range and not the
        /// touchpad click, each once and in order.</summary>
        public static TouchControllerGamepadSurface Of(IEnumerable<int> axes, IEnumerable<int> buttons, bool hasPov)
        {
            var a = new SortedSet<int>();
            if (axes != null)
                foreach (int x in axes) if (x >= 0 && x < TouchControllerDevice.AxisSlots) a.Add(x);
            var b = new SortedSet<int>();
            if (buttons != null)
                foreach (int x in buttons) if (x >= 0 && x < CustomInputState.MaxButtons && x != TouchControllerDevice.TouchpadClick) b.Add(x);
            var axisList = new int[a.Count];
            a.CopyTo(axisList);
            var buttonList = new int[b.Count];
            b.CopyTo(buttonList);
            return new TouchControllerGamepadSurface(axisList, buttonList, hasPov);
        }

        /// <summary>The axes, in order. Empty when the pad has none, which
        /// is a claim of none (ISdlInputDevice.SupportedAxisIndices).</summary>
        public int[] Axes { get; }

        /// <summary>The buttons, in order, without the touchpad click.</summary>
        public int[] Buttons { get; }

        /// <summary>Whether the pad has a D-pad, its one hat.</summary>
        public bool HasPov { get; }

        public bool HasAxis(int axis) => Array.BinarySearch(Axes, axis) >= 0;

        public bool HasButton(int button) => Array.BinarySearch(Buttons, button) >= 0;

        /// <summary>The buttons the Devices page shows, in order: the
        /// surface's, and the touchpad click when the pad has a touchpad.</summary>
        public int[] ButtonIndices(bool touchpad)
        {
            var list = new List<int>(Buttons.Length + 1);
            list.AddRange(Buttons);
            if (touchpad) list.Add(TouchControllerDevice.TouchpadClick);
            list.Sort();
            return list.ToArray();
        }

        /// <summary>The highest extended button (11 to
        /// <see cref="TouchControllerDevice.LastExtendedButton"/>, the touchpad click aside) on the
        /// surface, or -1: what the pad's slot range reaches past the
        /// standard eleven.</summary>
        public int ExtendedMax
        {
            get
            {
                int max = -1;
                foreach (int b in Buttons)
                    if (b > TouchControllerDevice.StandardButtons - 1 && b <= TouchControllerDevice.LastExtendedButton && b != TouchControllerDevice.TouchpadClick && b > max) max = b;
                return max;
            }
        }

        /// <summary>Each axis, button and the hat as a mapping source, named
        /// as the gamepad layout names them. The touchpad's fingers and click
        /// are not here: the mapping picker lists a touchpad's own sources
        /// once, from its touchpad.</summary>
        public DeviceObjectItem[] Objects()
        {
            var items = new DeviceObjectItem[Axes.Length + Buttons.Length + (HasPov ? 1 : 0)];
            int i = 0;
            foreach (int a in Axes)
                items[i++] = new DeviceObjectItem
                {
                    InputIndex = a,
                    ObjectTypeGuid = AxisGuids[a],
                    Name = AxisNames[a],
                    ObjectType = DeviceObjectTypeFlags.AbsoluteAxis,
                    Offset = a * 4
                };
            foreach (int b in Buttons)
                items[i++] = new DeviceObjectItem
                {
                    InputIndex = b,
                    ObjectTypeGuid = ObjectGuid.Button,
                    Name = b < TouchControllerDevice.StandardButtons ? ButtonNames[b] : GamepadObjectNames.Button(b),
                    ObjectType = DeviceObjectTypeFlags.PushButton,
                    Offset = (TouchControllerDevice.AxisSlots + b) * 4
                };
            if (HasPov)
                items[i] = new DeviceObjectItem
                {
                    InputIndex = 0,
                    ObjectTypeGuid = ObjectGuid.PovController,
                    Name = "D-Pad",
                    ObjectType = DeviceObjectTypeFlags.PointOfViewController,
                    Offset = (TouchControllerDevice.AxisSlots + TouchControllerDevice.StandardButtons) * 4
                };
            return items;
        }

        /// <summary>Whether two surfaces have the same axes, buttons and hat.</summary>
        public bool SameAs(TouchControllerGamepadSurface other)
            => other != null && HasPov == other.HasPov
               && Axes.AsSpan().SequenceEqual(other.Axes) && Buttons.AsSpan().SequenceEqual(other.Buttons);
    }

    /// <summary>
    /// The Touch Controller device's state (#599) as the touch windows'
    /// thread writes it and the poll thread reads it with no lock: the
    /// copy-on-write way a device that writes its own state keeps it, as
    /// <see cref="ProgramDevice"/> does in its own fields.
    ///
    /// <para>Every change takes <see cref="Gate"/>, clones the state it finds
    /// <see cref="Published"/>, edits the clone and publishes it with
    /// <see cref="PublishHeld"/>, one <c>Volatile.Write</c>. The device's
    /// surface is read and set under the same lock, so a change never lands
    /// on a surface it was not made for. A published state is never changed
    /// again, so the poll thread's one <c>Volatile.Read</c> sees a whole
    /// change or none of it, and copies it into a pooled buffer
    /// (<see cref="ReadPooled"/>) that lives one pass, as every device read
    /// does (<see cref="PooledInputStatePair"/>). Only the device keeps
    /// one.</para>
    /// </summary>
    internal sealed class TouchControllerStateCell
    {
        // Not volatile: it is read and written with Volatile by reference,
        // which a volatile field refuses (CS0420), as ProgramDevice notes.
        private CustomInputState _state;
        private readonly object _gate = new object();

        // The poll thread's two buffers. One reader thread by contract.
        private PooledInputStatePair _pool;

        public TouchControllerStateCell(CustomInputState initial)
        {
            Volatile.Write(ref _state, initial ?? new CustomInputState());
        }

        /// <summary>The lock every change takes.</summary>
        public object Gate => _gate;

        /// <summary>The state last published. Never changed after it was
        /// published: a change clones it first.</summary>
        public CustomInputState Published => Volatile.Read(ref _state);

        /// <summary>Publishes <paramref name="next"/>, the caller holding
        /// <see cref="Gate"/>.</summary>
        public void PublishHeld(CustomInputState next) => Volatile.Write(ref _state, next);

        /// <summary>The poll thread's read: the state last published, copied
        /// into a pooled buffer with no lock taken.</summary>
        public CustomInputState ReadPooled() => CopyPooled(Volatile.Read(ref _state));

        /// <summary>A state copied into the next pooled buffer. The poll
        /// thread only.</summary>
        private CustomInputState CopyPooled(CustomInputState source)
        {
            var dst = _pool.Next();
            source.CopyInto(dst);
            return dst;
        }
    }
}
