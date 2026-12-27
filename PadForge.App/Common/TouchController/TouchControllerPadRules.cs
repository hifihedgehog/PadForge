using System;
using System.Globalization;
using System.Text;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Resources.Strings;

namespace PadForge.Common.TouchController
{
    /// <summary>
    /// What a Touch Controller pad holds (#599), each limit set by what the
    /// Touch Controller carries and draws. <see cref="TouchControllerPads"/> keeps
    /// every pad through <see cref="Clean"/>, on a save and on a load of
    /// PadForge.xml, so a pad written by hand comes inside the same limits
    /// as one made in Arrange.
    /// </summary>
    public static class TouchControllerPadRules
    {
        /// <summary>The longest name, in UTF-16 units: what the page's and
        /// Arrange's name boxes take. A longer name is cut at the last whole
        /// character that fits, so a surrogate pair or a letter and its
        /// accent are never parted.</summary>
        public const int MaxNameLength = 40;

        /// <summary>
        /// The longest label, in UTF-16 units: the same as a pad's name, so
        /// the name box and the label box take one rule. A label names what
        /// one control does. At PadForge's smallest type size, 12, forty
        /// letters of Segoe UI Variable Text take about 237 pixels at 100%
        /// (5.92 a letter on average, measured), which a wide trigger or
        /// touch area shows whole. The renderer fits a label to every
        /// smaller control, down to 12, and cuts it whole below that.
        /// </summary>
        public const int MaxLabelLength = MaxNameLength;

        /// <summary>The smallest controls, <see cref="PadPlacement.Smallest"/>
        /// units a side, each with its hit shape grown
        /// <see cref="PadScene.HitMarginUnits"/> units all round, that fit
        /// side by side along the 100 units of a screen's shorter side.</summary>
        public const int ControlsPerSide = (int)(PadPlacement.Short / (PadPlacement.Smallest + 2 * PadScene.HitMarginUnits));

        /// <summary>
        /// The most controls a pad holds: 64, the smallest controls whose
        /// whole hit shapes fit on a square screen's board, 8 rows of 8, each
        /// shape short only of the half pixel PadScene keeps between two
        /// clusters' shapes. One more of them would cut into a neighbor's hit
        /// shape, which then gives a thumb less than its margin. A screen of
        /// any other shape has a longer side, so it holds these 64 with
        /// room.
        /// </summary>
        public const int MaxControls = ControlsPerSide * ControlsPerSide;

        /// <summary>The highest button slot the device carries: Misc 6, the
        /// last of the gamepad layout's extended buttons, which is as far as
        /// the device's slot range reaches (TouchControllerDevice.LastExtendedButton,
        /// TouchControllerDevice.NumButtons and RawButtonCount). A mapping
        /// recorded by pressing a control reads only the buttons the device
        /// lists or counts, so a higher button could not be recorded. Slot 16
        /// is the touch area's click, which a button cannot be: a button
        /// there would press nothing, so it is not kept.</summary>
        public const int MaxButtonCode = TouchControllerDevice.LastExtendedButton;

        /// <summary>A stick drives its code's axis and the next, so its code
        /// is at most the fifth of the device's six axes.</summary>
        public const int MaxStickCode = TouchControllerDevice.AxisSlots - 2;

        /// <summary>A trigger drives its code's axis, one of the six.</summary>
        public const int MaxTriggerCode = TouchControllerDevice.AxisSlots - 1;

        /// <summary>The narrowest side a control keeps, in units: two of the
        /// renderer's strokes, below which a control's drawing is all
        /// border.</summary>
        public const double MinSideUnits = 2 * PadRenderer.StrokeUnits;

        /// <summary>The places that shares of a screen and the screen's shape
        /// are kept to: 0.0001 of a side is under a pixel on any display up
        /// to 7680 pixels across.</summary>
        public const int Places = 4;

        /// <summary>The longest id the store gives or takes.</summary>
        public const int MaxIdLength = 32;

        /// <summary>An id the store takes: 1 to 32 ASCII letters and
        /// digits.</summary>
        public static bool IsId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength) return false;
            foreach (char c in id)
                if (!char.IsAsciiLetterOrDigit(c)) return false;
            return true;
        }

        /// <summary>A pad's name as the store keeps it: on one line, without
        /// what PadForge.xml cannot hold, trimmed, cut whole at
        /// <see cref="MaxNameLength"/> and trimmed again. A name left empty is
        /// the Touch Controller's own, in the language in use.</summary>
        public static string NameOf(string name)
        {
            string kept = TypedName(name);
            return kept.Length > 0 ? kept : Strings.Instance.Dashboard_TouchController;
        }

        /// <summary>A name typed in a name box as the store keeps it, or
        /// empty when nothing of it is kept, for a box where empty keeps the
        /// pad's name as it was.</summary>
        public static string TypedName(string name) => Cut(OneLine(name), MaxNameLength);

        /// <summary>A control's label as the store keeps it, as a name is,
        /// cut at <see cref="MaxLabelLength"/>. Empty is no label of its own.</summary>
        public static string LabelOf(string label) => Cut(OneLine(label), MaxLabelLength);

        /// <summary>A control's slot code inside what the device carries for
        /// its kind, or -1 when no code of that kind is carried there (a
        /// button at the touch area's click). A D-pad and a touch area carry
        /// 0: the device has one hat and one touchpad.</summary>
        public static int CodeOf(string kind, int code) => kind switch
        {
            TouchControllerControlKinds.Button => code == TouchControllerDevice.TouchpadClick ? -1 : Math.Clamp(code, 0, MaxButtonCode),
            TouchControllerControlKinds.Stick => Math.Clamp(code, 0, MaxStickCode),
            TouchControllerControlKinds.Slider => Math.Clamp(code, 0, MaxTriggerCode),
            _ => 0,
        };

        /// <summary>
        /// The pad as the store keeps it, a new object that shares nothing
        /// with <paramref name="pad"/>: every control of one of the five
        /// kinds, with a code the device carries, each choice only on its own
        /// kind and only as one of its values, each place and size on its
        /// screen, the grip's pairs only whole, and the shapes of the screens
        /// inside their range. The id is copied as it is: the store gives
        /// ids. Every control is kept, however many: the store refuses or
        /// cuts a pad of more than <see cref="MaxControls"/>.
        /// </summary>
        internal static TouchControllerPad Clean(TouchControllerPad pad)
        {
            var clean = new TouchControllerPad { Id = pad.Id, Name = NameOf(pad.Name) };
            clean.Aspect = FirstAspect(pad.Aspect);
            clean.Aspect2 = SecondAspect(pad.Aspect2, clean.Aspect);
            var first = PadPlacement.Board(clean.Aspect);
            var second = clean.Aspect2 > 0 ? PadPlacement.Board(clean.Aspect2) : default;
            foreach (var w in pad.Controls ?? new())
            {
                if (w == null || !TouchControllerControlKinds.IsKind(w.Kind)) continue;
                int code = CodeOf(w.Kind, w.Code);
                if (code < 0) continue;
                var c = new TouchControllerControl { Kind = w.Kind, Code = code, Label = LabelOf(w.Label) };
                (c.X, c.Y, c.W, c.H) = Place(w.X, w.Y, w.W, w.H, w.Kind, first);
                if (clean.Aspect2 > 0 && w.HasSecond)
                {
                    c.HasSecond = true;
                    (c.X2, c.Y2, c.W2, c.H2) = Place(w.X2, w.Y2, w.W2, w.H2, w.Kind, second);
                }
                c.Shape = w.Kind == TouchControllerControlKinds.Button && w.Shape is TouchControllerControl.ShapeRound or TouchControllerControl.ShapePill ? w.Shape : null;
                c.StickMode = w.Kind == TouchControllerControlKinds.Stick && w.StickMode is TouchControllerControl.StickFloating or TouchControllerControl.StickFixed ? w.StickMode : null;
                c.DpadWays = w.Kind == TouchControllerControlKinds.Dpad && w.DpadWays is 4 or 8 ? w.DpadWays : 0;
                c.TriggerStyle = w.Kind == TouchControllerControlKinds.Slider && w.TriggerStyle is TouchControllerControl.TriggerSlide or TouchControllerControl.TriggerPress ? w.TriggerStyle : null;
                clean.Controls.Add(c);
            }
            var g = pad.Grip;
            if (g != null)
            {
                var grip = new TouchControllerGrip();
                if (g.HasFirst && double.IsFinite(g.X) && double.IsFinite(g.Y))
                {
                    grip.HasFirst = true;
                    grip.X = Share(g.X);
                    grip.Y = Share(g.Y);
                }
                if (clean.Aspect2 > 0 && g.HasSecond && double.IsFinite(g.X2) && double.IsFinite(g.Y2))
                {
                    grip.HasSecond = true;
                    grip.X2 = Share(g.X2);
                    grip.Y2 = Share(g.Y2);
                }
                if (grip.HasFirst || grip.HasSecond) clean.Grip = grip;
            }
            return clean;
        }

        /// <summary>The first arrangement's screen. Every Touch Controller
        /// pad is made on a screen, so a shape that is missing or no number
        /// reads as <see cref="PadPlacement.FallbackAspect"/>, and one past
        /// the range is brought inside it.</summary>
        private static double FirstAspect(double aspect)
            => Math.Round(double.IsFinite(aspect) && aspect > 0
                ? Math.Clamp(aspect, PadPlacement.AspectLeast, PadPlacement.AspectMost)
                : PadPlacement.FallbackAspect, Places);

        /// <summary>The second arrangement's screen, or 0 for none: kept
        /// only for the other way of holding a screen, since one arrangement
        /// is for a screen held sideways and the other for one held upright.</summary>
        private static double SecondAspect(double aspect2, double aspect)
        {
            if (!double.IsFinite(aspect2) || aspect2 <= 0) return 0;
            double kept = Math.Round(Math.Clamp(aspect2, PadPlacement.AspectLeast, PadPlacement.AspectMost), Places);
            return (kept >= 1) == (aspect >= 1) ? 0 : kept;
        }

        /// <summary>A control's box as shares of its screen, wholly on it:
        /// each side at least <see cref="MinSideUnits"/> on the screen's board
        /// and at most the screen. A size that is no number is the kind's
        /// size for a new control (PadPlacement.SizeOf), and a place that is
        /// no number is the screen's top left.</summary>
        private static (double X, double Y, double W, double H) Place(double x, double y, double w, double h,
            string kind, (double W, double H) board)
        {
            var size = PadPlacement.SizeOf(kind);
            double width = Side(w, size.W, board.W), height = Side(h, size.H, board.H);
            return (Along(x, width), Along(y, height), width, height);
        }

        private static double Side(double share, double newUnits, double boardUnits)
        {
            double least = Math.Min(1, MinSideUnits / boardUnits);
            double v = double.IsFinite(share) ? share : newUnits / boardUnits;
            return Math.Round(Math.Clamp(v, least, 1), Places);
        }

        private static double Along(double share, double side)
        {
            double most = Math.Max(0, 1 - side);
            double v = double.IsFinite(share) ? Math.Clamp(share, 0, most) : 0;
            return Math.Min(Math.Round(v, Places), most);
        }

        private static double Share(double v) => Math.Round(Math.Clamp(v, 0, 1), Places);

        /// <summary>The text on one line, without the characters PadForge.xml
        /// cannot hold (a lone surrogate, a control character outside a
        /// line's breaks), each line break, tab, line separator or paragraph
        /// separator a space, since each would start a new line where the
        /// label is drawn, and trimmed.</summary>
        private static string OneLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string safe = XmlSafeText.Clean(text);
            StringBuilder kept = null;
            for (int i = 0; i < safe.Length; i++)
            {
                char c = safe[i];
                if (!char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c)
                    is not (UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                {
                    kept?.Append(c);
                    continue;
                }
                kept ??= new StringBuilder(safe.Length).Append(safe, 0, i);
                kept.Append(' ');
            }
            return (kept?.ToString() ?? safe).Trim();
        }

        /// <summary>The text cut at the last whole character within
        /// <paramref name="most"/> UTF-16 units, and trimmed.</summary>
        private static string Cut(string text, int most)
        {
            if (text.Length <= most) return text;
            int end = 0;
            while (end < text.Length)
            {
                int next = end + StringInfo.GetNextTextElementLength(text, end);
                if (next > most) break;
                end = next;
            }
            return text.Substring(0, end).TrimEnd();
        }
    }
}
