using System;
using System.Collections.Generic;
using PadForge.Services;

namespace PadForge.Common.TouchController
{
    /// <summary>The five kinds of control a Touch Controller pad has (#599),
    /// as PadForge.xml spells them.</summary>
    public static class TouchControllerControlKinds
    {
        public const string Button = "button";
        public const string Stick = "stick";
        /// <summary>A trigger.</summary>
        public const string Slider = "slider";
        public const string Dpad = "dpad";
        public const string Touch = "touch";

        public static bool IsKind(string kind) => kind is Button or Stick or Slider or Dpad or Touch;
    }

    /// <summary>One control of a pad (#599): its place in the pad's first
    /// arrangement as shares of that screen, and in the second when the pad
    /// has one, its slot code, its label and its kind's choice. A choice left
    /// null or 0 is the kind's default.</summary>
    public sealed class TouchControllerControl
    {
        public string Kind = TouchControllerControlKinds.Button;
        public double X = 0.1, Y = 0.1, W = 0.1, H = 0.1;

        /// <summary>True when the control has a place in the pad's second
        /// arrangement.</summary>
        public bool HasSecond;
        public double X2, Y2, W2, H2;

        /// <summary>A button's slot (A is 0), a stick's first axis (0 left,
        /// 3 right), a trigger's axis (2 left, 5 right). A D-pad and a touch
        /// area carry 0. TouchControllerPadRules gives each kind's range.</summary>
        public int Code;
        public string Label = "";

        /// <summary>A button's shape: "round" draws a circle as wide as its
        /// box is short, at the box's middle, and Arrange keeps it as wide as
        /// it is tall. "pill" draws the box with ends as round as its short
        /// side, which is a circle when the box is square. Null is the
        /// pill.</summary>
        public string Shape;

        /// <summary>A stick's mode: "floating", "fixed", or null for fixed.</summary>
        public string StickMode;

        /// <summary>A D-pad's ways: 8, 4, or 0 for 8.</summary>
        public int DpadWays;

        /// <summary>A trigger's style: "slide", "press", or null for slide.</summary>
        public string TriggerStyle;

        public const string ShapeRound = "round", ShapePill = "pill";
        public const string StickFloating = "floating", StickFixed = "fixed";
        public const string TriggerSlide = "slide", TriggerPress = "press";

        public bool IsFloatingStick => Kind == TouchControllerControlKinds.Stick && StickMode == StickFloating;
        public bool IsFourWayDpad => Kind == TouchControllerControlKinds.Dpad && DpadWays == 4;
        public bool IsPressTrigger => Kind == TouchControllerControlKinds.Slider && TriggerStyle == TriggerPress;

        public TouchControllerControl Clone() => (TouchControllerControl)MemberwiseClone();

        /// <summary>Whether two controls are the same in every field.</summary>
        public bool SameAs(TouchControllerControl other)
            => other != null && Kind == other.Kind && X.Equals(other.X) && Y.Equals(other.Y) && W.Equals(other.W) && H.Equals(other.H)
               && HasSecond == other.HasSecond && X2.Equals(other.X2) && Y2.Equals(other.Y2) && W2.Equals(other.W2) && H2.Equals(other.H2)
               && Code == other.Code && Label == other.Label && Shape == other.Shape && StickMode == other.StickMode
               && DpadWays == other.DpadWays && TriggerStyle == other.TriggerStyle;
    }

    /// <summary>Where the Touch Controller's grip sits (#599): its middle as
    /// shares of each arrangement's screen. A pad without a grip shows it at
    /// the top's middle.</summary>
    public sealed class TouchControllerGrip
    {
        public bool HasFirst;
        public double X, Y;
        public bool HasSecond;
        public double X2, Y2;

        public TouchControllerGrip Clone() => (TouchControllerGrip)MemberwiseClone();

        public bool SameAs(TouchControllerGrip other)
            => other != null && HasFirst == other.HasFirst && X.Equals(other.X) && Y.Equals(other.Y)
               && HasSecond == other.HasSecond && X2.Equals(other.X2) && Y2.Equals(other.Y2);
    }

    /// <summary>
    /// A Touch Controller pad (#599): its id, its name, the shape of the
    /// screen of each arrangement, its controls and its grip.
    /// <see cref="TouchControllerPads"/> keeps the pads, in PadForge.xml with the
    /// Touch Controller's settings, and hands out copies.
    /// </summary>
    public sealed class TouchControllerPad
    {
        /// <summary>The store's id, or null for a pad not saved yet. A
        /// profile names the pad it shows by it, so it never changes.</summary>
        public string Id;
        public string Name = "";

        /// <summary>The first arrangement's screen, its width over its
        /// height.</summary>
        public double Aspect;

        /// <summary>The second arrangement's screen, or 0 when the pad has
        /// one arrangement.</summary>
        public double Aspect2;

        public List<TouchControllerControl> Controls = new();

        /// <summary>The grip's place, or null for the top's middle.</summary>
        public TouchControllerGrip Grip;

        public TouchControllerPad Clone()
        {
            var copy = (TouchControllerPad)MemberwiseClone();
            copy.Controls = new List<TouchControllerControl>(Controls?.Count ?? 0);
            if (Controls != null)
                foreach (var w in Controls) copy.Controls.Add(w?.Clone());
            copy.Grip = Grip?.Clone();
            return copy;
        }

        /// <summary>Whether two pads are the same in every field, their ids
        /// included: what the Touch Controller compares to tell a pad changed
        /// elsewhere from the one its windows show.</summary>
        public bool SameAs(TouchControllerPad other)
        {
            if (other == null || Id != other.Id || Name != other.Name || !Aspect.Equals(other.Aspect) || !Aspect2.Equals(other.Aspect2))
                return false;
            if ((Grip == null) != (other.Grip == null) || (Grip != null && !Grip.SameAs(other.Grip))) return false;
            int n = Controls?.Count ?? 0;
            if (n != (other.Controls?.Count ?? 0)) return false;
            for (int i = 0; i < n; i++)
            {
                var a = Controls[i];
                var b = other.Controls[i];
                if (a == null ? b != null : !a.SameAs(b)) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// The Touch Controller's pads (#599), kept in PadForge.xml with its
    /// settings (<see cref="TouchControllerData.Pads"/>), once for every
    /// profile to choose from. It mirrors the NFC tags' registry
    /// (NfcTagRegistry): a static list under one lock, a load from the
    /// settings file and a save into it that SettingsService makes
    /// (LoadAppSettings, BuildAppSettings), and events raised outside the
    /// lock. Every pad goes in through <see cref="TouchControllerPadRules.Clean"/>,
    /// and every read hands out a copy, so nothing a caller does to a pad it
    /// holds reaches the store.
    /// </summary>
    public static class TouchControllerPads
    {
        private static readonly object _lock = new();
        private static List<TouchControllerPad> _pads = new();

        /// <summary>Every pad, in the order they were made. A pad saved
        /// again keeps its place.</summary>
        public static List<TouchControllerPad> All()
        {
            lock (_lock)
            {
                var result = new List<TouchControllerPad>(_pads.Count);
                foreach (var p in _pads) result.Add(p.Clone());
                return result;
            }
        }

        /// <summary>A copy of the pad with that id, or null.</summary>
        public static TouchControllerPad Find(string id)
        {
            if (!TouchControllerPadRules.IsId(id)) return null;
            lock (_lock)
            {
                foreach (var p in _pads)
                    if (p.Id == id) return p.Clone();
            }
            return null;
        }

        /// <summary>
        /// Saves the pad under its id, or a new pad under a new id. Returns
        /// the id and sets it on the pad, which is the only change made to
        /// the object passed in. The store keeps the pad as its rules give it
        /// (<see cref="TouchControllerPadRules.Clean"/>), so the kept pad is
        /// <see cref="Find"/>'s, which can differ from the object passed (a
        /// name trimmed, a share kept to four places, a place brought on its
        /// screen). Null, and nothing saved, when the pad has no control the
        /// rules keep or more than <see cref="TouchControllerPadRules.MaxControls"/>.
        /// An id the store does not hold is kept as given, so a pad removed
        /// elsewhere while Arrange had it open comes back under the id a
        /// profile still names. An id the rules refuse is replaced.
        /// </summary>
        public static string Save(TouchControllerPad pad)
        {
            if (pad == null) return null;
            var clean = TouchControllerPadRules.Clean(pad);
            if (clean.Controls.Count == 0 || clean.Controls.Count > TouchControllerPadRules.MaxControls) return null;
            string id;
            lock (_lock)
            {
                id = TouchControllerPadRules.IsId(pad.Id) ? pad.Id : NewIdLocked();
                clean.Id = id;
                int at = _pads.FindIndex(p => p.Id == id);
                if (at >= 0) _pads[at] = clean;
                else _pads.Add(clean);
            }
            pad.Id = id;
            Changed?.Invoke();
            return id;
        }

        /// <summary>Removes the pad with that id. True when it was there.</summary>
        public static bool Delete(string id)
        {
            if (!TouchControllerPadRules.IsId(id)) return false;
            bool removed;
            lock (_lock) removed = _pads.RemoveAll(p => p.Id == id) > 0;
            if (removed) Changed?.Invoke();
            return removed;
        }

        /// <summary>Every pad in the order the Touch Controller lists them:
        /// by name, ignoring case, then by id. The page's Pads card and Show
        /// Touch Controller Pad's next and previous both use this one.</summary>
        public static List<TouchControllerPad> Ordered()
        {
            var pads = All();
            pads.Sort(Compare);
            return pads;
        }

        /// <summary>The order of <see cref="Ordered"/>.</summary>
        public static int Compare(TouchControllerPad a, TouchControllerPad b)
        {
            int byName = string.Compare(a?.Name ?? "", b?.Name ?? "", StringComparison.CurrentCultureIgnoreCase);
            return byName != 0 ? byName : string.CompareOrdinal(a?.Id ?? "", b?.Id ?? "");
        }

        /// <summary>The first pad in <see cref="Ordered"/>'s order whose name
        /// is <paramref name="name"/>, ignoring case and the spaces at its
        /// ends, or null. Several pads may share a name, and the first of them
        /// is the one a name picks.</summary>
        public static TouchControllerPad FindByName(string name)
        {
            string wanted = (name ?? "").Trim();
            if (wanted.Length == 0) return null;
            foreach (var pad in Ordered())
                if (string.Equals((pad.Name ?? "").Trim(), wanted, StringComparison.CurrentCultureIgnoreCase))
                    return pad;
            return null;
        }

        /// <summary>The pad <paramref name="step"/> places after the one with
        /// id <paramref name="fromId"/> in <see cref="Ordered"/>'s order,
        /// going round at either end: 1 the next, -1 the previous. When
        /// <paramref name="fromId"/> is none of them, the first pad for a
        /// step forward and the last for a step back. Null when there are no
        /// pads.</summary>
        public static TouchControllerPad Step(string fromId, int step)
        {
            var pads = Ordered();
            if (pads.Count == 0) return null;
            int at = pads.FindIndex(p => p.Id == fromId);
            if (at < 0) return pads[step < 0 ? pads.Count - 1 : 0];
            int next = ((at + step) % pads.Count + pads.Count) % pads.Count;
            return pads[next];
        }

        /// <summary>Raised after a pad is saved or removed, on the thread
        /// that did it, outside the store's lock. MainWindow marks
        /// PadForge.xml dirty on it.</summary>
        public static event Action Changed;

        /// <summary>Raised after <see cref="Load"/> puts the whole list in
        /// place, on the thread that did it, outside the store's lock: a
        /// settings load, a reload, or an Undo that puts the app settings
        /// back. A load changes nothing that has to be saved, so it is not
        /// <see cref="Changed"/>.</summary>
        public static event Action Reloaded;

        /// <summary>
        /// Puts the pads of a settings file in place of the store's (the
        /// settings load). Null, a file from before the Touch Controller or
        /// one without pads, leaves none. Each pad comes inside the rules as a
        /// saved one does. One with no control the rules keep is left out,
        /// one with more than <see cref="TouchControllerPadRules.MaxControls"/> keeps
        /// its first ones, and one without an id the rules take, or with an
        /// id an earlier pad of the file has, gets a new id.
        /// </summary>
        internal static void Load(IEnumerable<TouchControllerPadData> saved)
        {
            var list = new List<TouchControllerPad>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (saved != null)
            {
                foreach (var data in saved)
                {
                    if (data == null) continue;
                    var clean = TouchControllerPadRules.Clean(FromData(data));
                    if (clean.Controls.Count == 0) continue;
                    if (clean.Controls.Count > TouchControllerPadRules.MaxControls)
                        clean.Controls.RemoveRange(TouchControllerPadRules.MaxControls, clean.Controls.Count - TouchControllerPadRules.MaxControls);
                    if (!TouchControllerPadRules.IsId(clean.Id) || ids.Contains(clean.Id)) clean.Id = NewId(ids);
                    ids.Add(clean.Id);
                    list.Add(clean);
                }
            }
            lock (_lock) _pads = list;
            Reloaded?.Invoke();
        }

        /// <summary>The pads as the settings file keeps them (the settings
        /// save), or null when there are none.</summary>
        internal static TouchControllerPadData[] Saved()
        {
            lock (_lock)
            {
                if (_pads.Count == 0) return null;
                var result = new TouchControllerPadData[_pads.Count];
                for (int i = 0; i < result.Length; i++) result[i] = ToData(_pads[i]);
                return result;
            }
        }

        // A new id: twelve hex digits of a new GUID that no pad of the store
        // holds. The caller holds the lock.
        private static string NewIdLocked()
        {
            while (true)
            {
                string id = Guid.NewGuid().ToString("N").Substring(0, 12);
                if (!_pads.Exists(p => p.Id == id)) return id;
            }
        }

        // A new id that no pad of the list being loaded holds.
        private static string NewId(HashSet<string> taken)
        {
            while (true)
            {
                string id = Guid.NewGuid().ToString("N").Substring(0, 12);
                if (!taken.Contains(id)) return id;
            }
        }

        internal static TouchControllerPadData ToData(TouchControllerPad pad)
        {
            var controls = new TouchControllerControlData[pad.Controls.Count];
            for (int i = 0; i < controls.Length; i++)
            {
                var w = pad.Controls[i];
                controls[i] = new TouchControllerControlData
                {
                    Kind = w.Kind, X = w.X, Y = w.Y, W = w.W, H = w.H, Code = w.Code,
                    Label = string.IsNullOrEmpty(w.Label) ? null : w.Label,
                    Shape = w.Shape, StickMode = w.StickMode, DpadWays = w.DpadWays, TriggerStyle = w.TriggerStyle,
                    Second = w.HasSecond ? new TouchControllerBoxData { X = w.X2, Y = w.Y2, W = w.W2, H = w.H2 } : null,
                };
            }
            var g = pad.Grip;
            return new TouchControllerPadData
            {
                Id = pad.Id, Name = pad.Name, Aspect = pad.Aspect, Aspect2 = pad.Aspect2, Controls = controls,
                Grip = g is { HasFirst: true } ? new TouchControllerPointData { X = g.X, Y = g.Y } : null,
                Grip2 = g is { HasSecond: true } ? new TouchControllerPointData { X = g.X2, Y = g.Y2 } : null,
            };
        }

        // The pad as the file gave it, before the rules: a number the file
        // left out is NaN, which the rules give a value.
        internal static TouchControllerPad FromData(TouchControllerPadData data)
        {
            var pad = new TouchControllerPad { Id = data.Id, Name = data.Name ?? "", Aspect = data.Aspect, Aspect2 = data.Aspect2 };
            foreach (var c in data.Controls ?? Array.Empty<TouchControllerControlData>())
            {
                if (c == null) continue;
                var w = new TouchControllerControl
                {
                    Kind = c.Kind, X = c.X, Y = c.Y, W = c.W, H = c.H, Code = c.Code, Label = c.Label ?? "",
                    Shape = c.Shape, StickMode = c.StickMode, DpadWays = c.DpadWays, TriggerStyle = c.TriggerStyle,
                };
                if (c.Second is { } s)
                {
                    w.HasSecond = true;
                    w.X2 = s.X; w.Y2 = s.Y; w.W2 = s.W; w.H2 = s.H;
                }
                pad.Controls.Add(w);
            }
            if (data.Grip != null || data.Grip2 != null)
            {
                pad.Grip = new TouchControllerGrip();
                if (data.Grip is { } a) { pad.Grip.HasFirst = true; pad.Grip.X = a.X; pad.Grip.Y = a.Y; }
                if (data.Grip2 is { } b) { pad.Grip.HasSecond = true; pad.Grip.X2 = b.X; pad.Grip.Y2 = b.Y; }
            }
            return pad;
        }
    }
}
